# To Do - Retro Edition

A Windows 11 to-do app that looks like one Windows XP era sticky note and syncs with Google Tasks. C# / .NET 10, WPF.
The note is both the app and the desktop widget; there is no other main window. The public name is "To Do - Retro Edition".

## Commands

```powershell
dotnet build src/RetroTodo.App
dotnet test tests/RetroTodo.Core.Tests          # about 10 seconds
dotnet run --project src/RetroTodo.App          # not installed: no scheduled reminders, no start with Windows
powershell -ExecutionPolicy Bypass -File scripts/install.ps1     # build, install or update, start
powershell -ExecutionPolicy Bypass -File scripts/uninstall.ps1   # keeps the tasks
```

- `RETROTODO_DATA=<folder>` runs the app on another data folder. Always use it (or a package under another name) for trying
  things; the default `%LOCALAPPDATA%\RetroTodo` holds the person's real tasks and Google sign-in.
- `RETROTODO_SEEDS=first,count` makes the random sync test try other histories. Run a few hundred after changing the sync.
- `RetroTodo.exe quit` closes a running copy properly.

## Layout

- `src/RetroTodo.Core`: no UI. `TaskStore` (SQLite), `SyncEngine`, `GoogleTasksApi`, `TaskOrder`, `QuickText`, `BoardCard`.
- `src/RetroTodo.App`: `Note/`, `QuickAdd/`, `Tray/`, `Reminders/`, `BoardWidget/`, `Settings/`, `Sounds/`, `Sync/`, `Themes/`, `Package/AppxManifest.xml`.
- `tests/RetroTodo.Core.Tests`: `FakeGoogle` is a strict in-memory Google Tasks.
- `docs/`: the public website with the privacy policy and terms.

## Rules that are easy to break

**Storage**
- Change the database only by adding a numbered step to `TaskStore.Migrate()`. Never edit an old step.
- `TaskStore.Update` saves text, date and tick only. Order, parent, list and reminder have their own methods.

**Sync**
- Every task keeps what Google last had ("base"). Compare both sides with it; never overwrite blindly.
- Pull first, then push only what changed. For the same field, the unsent local edit wins.
- An edited task that seems gone must be looked for in every list before it is sent again, or it gets duplicated.
- Deletes are sent only after the 5 second undo has ended.
- `SyncEngine` is not thread-safe. It runs on the UI thread, and the person can change things at every `await`.
- Google has no due time, repeat or star fields. Order and parent change only through "move". Repeating tasks can't be
  subtasks or change lists; a refused move is undone here.
- Limit: 50,000 requests a day for the whole Google project, so lists out of view sync every 5 minutes.
- The only Google permission is `https://www.googleapis.com/auth/tasks`. Google verified the app with it; asking for more, or
  changing the app name, means a new review.

**App**
- Windows features (scheduled notifications, startup, widgets) need the package. Check `AppIdentity.IsInstalled`.
- The package turns off AppData virtualization, so installed and uninstalled copies share the same tasks.
- The Widgets Board card is an Adaptive Card drawn by `BoardCard`. Text people typed goes in the data part, never in the
  template, because the board runs `${...}`. The class ID in `BoardProvider.cs` and `AppxManifest.xml` must match.
- If the board provider fails to start, Windows hangs waiting for it; `App.StartBoard` only writes a trace message.
- The board drops every card element that does not fit, and its text boxes grow without limit. So the card shows at most as many
  lines as fit and has no multi-line boxes. Its real renderer is `AdaptiveCards.Rendering.WinUI3`, not the JavaScript one.
- The running `WidgetService` does not notice a newly registered package, so the card is missing from the "Add widgets" window
  until it restarts. `install.ps1` does that.
- Do not use Ctrl+Alt shortcuts: that is AltGr, which types characters on many European keyboards.
- The window is fixed and transparent; only the paper inside (`NoteRoot`) changes height. The position is saved in pixels.
- Colours come from `PaperTheme`; every pen needs a contrast of at least 4.5 on the darkest part of each paper.
- `done_days` keeps the streak even when finished tasks are deleted.
- Dates and labels are always in English (`InvariantCulture`), whatever the Windows language.
- Search must compare with the invariant culture: in Croatian, "š" is a letter of its own.

**Repository**
- This repository is public. Never commit the Google client file, tokens, databases, `demo/` or personal details.
- The policies in `docs/` are adapted from 37signals' (CC BY 4.0). Keep the credit.

## Status

All six planned phases are built: offline note, Google sync, organising, tray and reminders, Widgets Board card, and the finishing
touches (paper colours, settings, sounds, streak stamp, README).

Not tested yet: 150% scaling, two monitors, a repeating Google task, moving a family between lists on the real Google, a restart
with "Start with Windows" on, Windows' own high contrast themes.
