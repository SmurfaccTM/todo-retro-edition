# To Do - Retro Edition

A to-do list for Windows 11 that looks like one paper sticky note on your monitor, Windows XP style. It syncs with Google Tasks,
and also has a card for the Widgets Board.

<img src="docs/note.png" width="336" alt="A yellow sticky note titled My Tasks with handwritten tasks, due dates, notes and a 4 DAYS stamp">

## What it does

- **One note** that grows with your tasks, then scrolls. Keep it above other windows, or on the desktop behind them.
- **Google Tasks sync** in both directions, including lists, subtasks and order. It works offline and catches up later.
- **Lists, subtasks, due dates, notes and search,** with Today and Overdue views across all lists.
- **Quick add** from any program: type "call mum fri at 9" and it sets the date and a reminder.
- **Reminders** with Done and Snooze, also when the app is closed.
- **Widgets Board card** (Win+W) in three sizes: tick, add, and read or add to a task's notes.
- **Retro touches:** four paper colours, a stamp for days in a row, and pen and paper sounds (off at first).

## Install

You need Windows 11, the [.NET 10 SDK](https://dotnet.microsoft.com/download), and **Developer Mode** (in Windows Settings),
because the app is not signed.

```powershell
git clone https://github.com/SmurfaccTM/todo-retro-edition
cd todo-retro-edition
powershell -ExecutionPolicy Bypass -File scripts\install.ps1
```

Run the script again to update. `scripts\uninstall.ps1` removes the app and keeps your tasks, which are in `%LOCALAPPDATA%\RetroTodo`.

For the card, press **Win+W**, choose **+** and pin "To Do - Retro Edition".

## Connect Google

The app works without Google. To sync, it needs a Google client file, which is not part of this repository:

1. In the [Google Cloud console](https://console.cloud.google.com/), create a project and enable the **Google Tasks API**.
2. Set up the consent screen with the permission `https://www.googleapis.com/auth/tasks`.
3. Create an OAuth client of the type **Desktop app** and download its JSON file.
4. Click **Sign in with Google** at the bottom of the note and choose that file.

Sign-in happens in your own browser. The app never sees your password, and the sign-in is stored encrypted for your Windows account.

## Using the note

| To do this | Do this |
|---|---|
| Add a task | Type on the bottom line and press Enter |
| Edit | Click the text |
| Notes, due date, reminder, list | "…" next to the task |
| Finish | Tick the box |
| Delete | ✕ or the Delete key, with 5 seconds to undo (Ctrl+Z) |
| Reorder | Drag, or Alt+↑ / Alt+↓ |
| Make a subtask, or undo that | Drag right or left, Alt+→ / Alt+←, or Tab / Shift+Tab while typing |
| Search all lists | Ctrl+F |
| Switch, add, rename or delete a list | Click the title |
| Quick add from any program | Win+Alt+N (can be changed) |
| Settings, placement, sync, quit | Right-click the paper, or the icon next to the clock |

**Quick add** understands these at the end of the line: `today`, `tomorrow`, `fri`, `next fri`, `in 3 days`, `5 jan`, `5.1.`, and a time
such as `at 9`, `17:30` or `5pm`. A time also sets a reminder.

## Good to know

- Google Tasks only stores the date, so reminder times stay on your PC.
- Google does not allow repeating tasks to be subtasks or to change lists. The note puts them back and says so.
- Finished tasks older than 30 days are not brought in from Google.

## For developers

```powershell
dotnet build src/RetroTodo.App
dotnet test tests/RetroTodo.Core.Tests
```

[CLAUDE.md](CLAUDE.md) explains the layout and the rules that are easy to break.

[Privacy policy](docs/privacy.html) · [Terms of service](docs/terms.html)

## License

[MIT](LICENSE). The privacy policy and terms in `docs/` are adapted from
[37signals' policies](https://github.com/basecamp/policies) and stay under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).
