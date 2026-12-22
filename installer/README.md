# SlateGate

T-SQL productivity add-in for SQL Server Management Studio 21 and 22:
smart suggestions, live warnings, snippets, one-click formatting and results grid tools.

## Install

1. Close SSMS.
2. Double-click `SlateGate-Setup.exe` and click **Install** (no administrator rights needed; it installs for your Windows user).
3. Start SSMS. The menu is under **Extensions > SlateGate**.
4. Press `Ctrl+B, Ctrl+H` for a searchable list of all features and shortcuts.

SlateGate tells you in SSMS when a new version is available. To upgrade, close SSMS and run a newer `SlateGate-Setup.exe` (the button says **Update**). To remove, run it and click **Uninstall**.

Because the exe is not code-signed, Windows may show "Windows protected your PC". Click **More info**, then **Run anyway**.

For IT deployment: `SlateGate-Setup.exe /quiet` installs silently and `SlateGate-Setup.exe /uninstall /quiet` removes it.
Exit codes: 0 success, 1 failed, 2 SSMS is running, 3 SSMS not found.
`Install.cmd` / `Uninstall.cmd` with `SlateGate.vsix` remain available as a script-based alternative.

## What you get

| Feature | How to use it |
|---|---|
| Help and shortcuts | `Ctrl+B, Ctrl+H`, or Extensions > SlateGate > Help and Shortcuts. |
| Format SQL | `Ctrl+K, Ctrl+Y`, or right-click > Format SQL. Formats the selection, or the whole query when nothing is selected. One `Ctrl+Z` undoes it. |
| Suggestions | Just type. `Ctrl+Space` forces the list. `Tab` or `Enter` accepts, `Esc` closes. |
| Join suggestions | After `JOIN` the list starts with ready-made joins from foreign keys, existing code and matching column names; after `ON` it offers the join condition. |
| Procedure parameters | `EXEC dbo.Proc` and a space lists the parameters. |
| Fill-ins | `GROUP BY` and a space, or `INSERT INTO table` and a space. `Tab` accepts. `Ctrl+Shift+M` fills in the INSERT placeholders. |
| Function arguments | Shown after typing `(`. |
| Hover details | Point at a table, column, procedure, function or variable. |
| Live warnings | UPDATE / DELETE without WHERE, `= NULL`, unknown columns, joins without a condition. |
| Go to definition | `F12` |
| Rename alias | `F2` |
| Multiple cursors | `Shift+Alt+.` next occurrence, `Shift+Alt+;` all, `Shift+Alt+L` every list item, `Ctrl+Alt+Up / Down` above or below. All keys are in the help window. |
| Snippets | Type a shortcut (`ssf`, `st100`, `ij`, `btc`, ...) and press `Tab`. Manage them in Extensions > SlateGate > Snippet Manager. |
| Expand `SELECT *` | Put the cursor on the `*`, press `Ctrl+B, Ctrl+W`. |
| Grid aggregates | Select two or more cells in the results grid. Sum, Avg, Min, Max, Count, Distinct and Nulls appear in the SSMS status bar (bottom left). |
| Refresh suggestions | Automatic after a few seconds; `Ctrl+Shift+D` does it right away. |

Suggestions know your tables, views, columns, procedures and functions. They are read once per
server and database in the background (the first list after connecting may show only keywords for
a second or two) and are then kept in memory until you refresh or restart SSMS.

## Settings

Extensions > SlateGate > Options. Everything is stored as plain JSON in `%APPDATA%\SlateGate`:

- `settings.json` - formatting style and behaviour
- `snippets.json` - your snippets
- `usage.json` - how often you pick each suggestion (names only)

To give the whole team the same formatting style or snippets, copy `settings.json` and `snippets.json` to a colleague's
`%APPDATA%\SlateGate` folder.

## Things to know

- SlateGate turns off the SSMS option *Text Editor > Transact-SQL > General > Auto list members* so that two
  suggestion lists do not appear at once. Red squiggles and tooltips from SSMS keep working. If you ever
  disable SlateGate suggestions, tick that SSMS option again (and untick "Turn off the SSMS built-in
  suggestion list" in SlateGate Options).
- Formatting only changes whitespace and keyword casing. SlateGate checks the result against the original and
  cancels the format if anything else would change, so it cannot alter what your query does.
- Schema is read with the login of the active query window. With Microsoft Entra (Azure AD) interactive
  sign-in, loading can fail; suggestions then fall back to keywords, snippets and names found in the script.
- Nothing is sent anywhere. SlateGate only talks to the SQL Server you are connected to.

## Troubleshooting

Extensions > SlateGate > Open Log Folder (`%LOCALAPPDATA%\SlateGate\logs`). "About SlateGate" shows the last
schema loading error. Turn on *Detailed logging* in Options before reproducing a problem.

## Building from source

Requirements: Visual Studio 2022 or newer (any edition, or the Build Tools). Then:

```powershell
.\build.ps1
```

The package is written to `dist\`. Releases take their version from the pushed tag (e.g. `v1.3.0`); for
local builds use `.\build.ps1 -Version 1.3.0`. Always use a higher version than the installed one, otherwise
the installer reports "already installed".

Layout:

- `src\SlateGate.Core` - lexer, formatter, completion engine, snippets, aggregates. No SSMS dependency.
- `src\SlateGate.Ssms` - the SSMS extension (commands, editor integration, results grid monitor, dialogs).
- `src\SlateGate.Tests` - tests for the core, run by the build.
- `installer\` - install/uninstall scripts and this README, copied to `dist\` by the build.

## SlateGate Grid (sort and filter results)

Click a cell in the results grid and press **Ctrl+Shift+G** (or **Extensions > SlateGate > Open Results in SlateGate Grid**).
The result set opens in its own window. It works on the rows already returned and never re-runs the query.

- Click a column header to sort; click again for descending, a third time to clear. **Shift+click** adds more sort columns.
- The **▾** button on every header opens a filter: tick values, search values, or set a custom condition (contains, equals, >, <, is NULL...). Active filters turn the button red.
- **Search** box (Ctrl+F) shows rows where any column contains the text.
- Select cells to see Sum / Avg / Min / Max / Count at the bottom right.
- Right-click: Copy, Copy with headers, Copy as `IN (...)` list, Filter by this value, Exclude this value.
- **Export CSV...** saves the rows currently shown.
- Up to 500,000 rows are loaded.
