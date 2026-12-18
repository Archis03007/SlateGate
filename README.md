<div align="center">

<img src="assets/logo.png" alt="SlateGate logo" width="160" />

# SlateGate

**Smart T-SQL IntelliSense, snippets, one-click formatting and a power results grid — right inside SQL Server Management Studio.**

[![SSMS](https://img.shields.io/badge/SSMS-21%20%7C%2022-CC2927?style=for-the-badge&logo=microsoftsqlserver&logoColor=white)](#-requirements)
[![.NET Framework](https://img.shields.io/badge/.NET%20Framework-4.8-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)](#-building-from-source)
[![Platform](https://img.shields.io/badge/Windows-x64-0078D6?style=for-the-badge&logo=windows&logoColor=white)](#-requirements)
[![Latest release](https://img.shields.io/github/v/release/Archis03007/SlateGate?style=for-the-badge&color=2EA043&label=release)](https://github.com/Archis03007/SlateGate/releases/latest)
[![Build](https://img.shields.io/github/actions/workflow/status/Archis03007/SlateGate/release.yml?branch=main&style=for-the-badge&label=build)](https://github.com/Archis03007/SlateGate/actions/workflows/release.yml)
[![Downloads](https://img.shields.io/github/downloads/Archis03007/SlateGate/total?style=for-the-badge&color=blue)](https://github.com/Archis03007/SlateGate/releases)
[![No telemetry](https://img.shields.io/badge/telemetry-none-555?style=for-the-badge)](#-privacy--security)

[Features](#-features) ·
[Install](#-installation) ·
[Shortcuts](#%EF%B8%8F-keyboard-shortcuts) ·
[Snippets](#-snippets) ·
[Grid](#-slategate-grid) ·
[Settings](#%EF%B8%8F-settings) ·
[Build](#-building-from-source)

</div>

---

## ✨ Features

<table>
<tr>
<td width="50%" valign="top">

### 🧠 Context-aware suggestions
Knows your **tables, views, columns, procedures and functions** — plus aliases, CTEs, temp tables and table variables declared in the script. Schema is loaded once per server/database in the background and cached in memory.

</td>
<td width="50%" valign="top">

### 🔗 Join suggestions
After `JOIN`, the list starts with **ready-made joins built from foreign keys**. After `ON`, it offers the full join condition.

</td>
</tr>
<tr>
<td valign="top">

### 🎨 Safe one-click formatting
`Ctrl+K, Ctrl+Y` formats the selection or the whole query. Only whitespace and keyword casing change — SlateGate **verifies the token stream** and cancels if anything else would differ. One `Ctrl+Z` undoes it.

</td>
<td valign="top">

### ⚡ 45+ snippets
Type `ssf`, `st100`, `btc`, `cte`… and press `Tab`. Fully editable in the built-in **Snippet Manager**.

</td>
</tr>
<tr>
<td valign="top">

### 📊 Grid aggregates
Select cells in the SSMS results grid and see **Sum · Avg · Min · Max · Count · Distinct · Nulls** in the status bar instantly.

</td>
<td valign="top">

### 🗂️ SlateGate Grid
Open any result set in a dedicated window with **multi-column sort, Excel-style filters, search, CSV export** and smart copy (`IN (...)` lists, with headers).

</td>
</tr>
<tr>
<td valign="top">

### ✳️ Expand `SELECT *`
Cursor on `*` → `Ctrl+B, Ctrl+W` turns it into an explicit column list.

</td>
<td valign="top">

### 🔒 Local-only
No telemetry, no cloud calls. SlateGate only talks to the SQL Server you're already connected to.

</td>
</tr>
</table>

---

## 📋 Requirements

| | |
|---|---|
| **SSMS** | SQL Server Management Studio **21** or **22** (x64) |
| **OS** | Windows 10 / 11 |
| **Runtime** | .NET Framework 4.7.2+ (already present with SSMS) |
| **Permissions** | None — installs per-user, no admin rights needed |

---

## 🚀 Installation

### Option 1 — Setup wizard (recommended)

1. Download **`SlateGate-Setup.exe`** from the [latest release](https://github.com/Archis03007/SlateGate/releases/latest).
2. **Close SSMS.**
3. Run the setup and click **Install**.
4. Start SSMS → you'll find everything under **Extensions › SlateGate**.

> [!NOTE]
> The installer isn't code-signed yet, so Windows SmartScreen may show *"Windows protected your PC"*.
> Click **More info → Run anyway**.

**Upgrade:** run a newer `SlateGate-Setup.exe` (the button says **Update**).
**Uninstall:** run the setup again and click **Uninstall**.

### Option 2 — Silent / IT deployment

```powershell
SlateGate-Setup.exe /quiet              # install
SlateGate-Setup.exe /uninstall /quiet   # remove
```

| Exit code | Meaning |
|:---:|---|
| `0` | Success |
| `1` | Failed |
| `2` | SSMS is running |
| `3` | SSMS not found |

### Option 3 — Script-based

Download `SlateGate.vsix` together with `Install.cmd` / `Uninstall.cmd` from the release and run the `.cmd` file.

---

## ⌨️ Keyboard shortcuts

| Action | Shortcut |
|---|---|
| Format SQL (selection or whole query) | <kbd>Ctrl</kbd>+<kbd>K</kbd>, <kbd>Ctrl</kbd>+<kbd>Y</kbd> |
| Force the suggestion list | <kbd>Ctrl</kbd>+<kbd>Space</kbd> |
| Accept / close suggestion | <kbd>Tab</kbd> or <kbd>Enter</kbd> / <kbd>Esc</kbd> |
| Expand snippet | type shortcut + <kbd>Tab</kbd> |
| Expand `SELECT *` into columns | <kbd>Ctrl</kbd>+<kbd>B</kbd>, <kbd>Ctrl</kbd>+<kbd>W</kbd> |
| Refresh schema cache | <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>D</kbd> |
| Open results in SlateGate Grid | <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>G</kbd> |
| Search inside SlateGate Grid | <kbd>Ctrl</kbd>+<kbd>F</kbd> |

---

## 🧩 Snippets

Type the shortcut and press <kbd>Tab</kbd>. Manage, add or edit them in **Extensions › SlateGate › Snippet Manager**.

<details>
<summary><b>Show all built-in snippets</b></summary>
<br/>

| Shortcut | Expands to | Shortcut | Expands to |
|---|---|---|---|
| `ssf` | `SELECT * FROM` | `bt` | `BEGIN TRANSACTION` |
| `st100` | `SELECT TOP 100 * FROM` | `ct` | `COMMIT TRANSACTION` |
| `st1000` | `SELECT TOP 1000 * FROM` | `rt` | `ROLLBACK TRANSACTION` |
| `scf` | `SELECT COUNT(*) FROM` | `btc` | `BEGIN TRY … CATCH` with transaction |
| `sd` | `SELECT DISTINCT` | `tc` | `TRY … CATCH` |
| `ij` | `INNER JOIN` | `be` | `BEGIN … END` |
| `lj` | `LEFT JOIN` | `ifb` | `IF … BEGIN … END` |
| `rj` | `RIGHT JOIN` | `ife` | `IF EXISTS` |
| `fj` | `FULL JOIN` | `wl` | `WHILE` loop |
| `cj` | `CROSS JOIN` | `dv` | `DECLARE` variable |
| `ca` | `CROSS APPLY` | `dtt` | `DECLARE` table variable |
| `oa` | `OUTER APPLY` | `ctt` | `CREATE` temp table |
| `gb` | `GROUP BY` | `dtemp` | Drop temp table if exists |
| `ob` | `ORDER BY` | `ct2` | `CREATE TABLE` |
| `wh` | `WHERE` | `cp` | `CREATE PROCEDURE` |
| `ii` | `INSERT INTO … VALUES` | `cfn` | `CREATE` scalar `FUNCTION` |
| `iis` | `INSERT INTO … SELECT` | `cv` | `CREATE VIEW` |
| `upd` | `UPDATE … SET … WHERE` | `ci` | `CREATE INDEX` |
| `df` | `DELETE FROM … WHERE` | `cte` | Common table expression |
| `cs` | `CASE` expression | `rn` | `ROW_NUMBER()` |
| `cur` | Cursor loop | `sno` | `SET NOCOUNT ON` |
| `nl` | `WITH (NOLOCK)` | `hdr` | Comment header |
| `sp` | `sp_helptext` | `who` | Active requests |
| `fk` | Find foreign keys for a table | `fcol` | Find column by name |

</details>

---

## 🗂️ SlateGate Grid

Click a cell in the SSMS results grid and press <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>G</kbd>
(or **Extensions › SlateGate › Open Results in SlateGate Grid**). The result set opens in its own
window — it works on the rows already returned and **never re-runs the query**.

- **Sort** — click a header (asc → desc → clear). <kbd>Shift</kbd>+click adds more sort columns.
- **Filter** — the **▾** button on every header: tick values, search values, or set a custom condition (`contains`, `=`, `>`, `<`, `IS NULL`…). Active filters turn red.
- **Search** — <kbd>Ctrl</kbd>+<kbd>F</kbd> shows rows where any column contains the text.
- **Aggregates** — select cells to see Sum / Avg / Min / Max / Count at the bottom right.
- **Right-click** — Copy, Copy with headers, Copy as `IN (...)` list, Filter by / Exclude this value.
- **Export CSV…** — saves the rows currently shown.
- Handles up to **500,000 rows**. Follows the SSMS light / dark theme.

---

## ⚙️ Settings

**Extensions › SlateGate › Options**. Everything is stored as plain JSON:

| File | Location | Contents |
|---|---|---|
| `settings.json` | `%APPDATA%\SlateGate` | Formatting style and behaviour |
| `snippets.json` | `%APPDATA%\SlateGate` | Your snippets |
| `slategate-yyyyMMdd.log` | `%LOCALAPPDATA%\SlateGate\logs` | Diagnostic logs |

> [!TIP]
> **Team-wide style:** copy `settings.json` and `snippets.json` into a colleague's `%APPDATA%\SlateGate`
> folder and everyone formats the same way.

---

## 💡 Good to know

- **Built-in IntelliSense list:** SlateGate turns off *Text Editor › Transact-SQL › General › Auto list members*
  so two suggestion lists don't appear at once. Red squiggles and tooltips from SSMS keep working.
  If you disable SlateGate suggestions, re-tick that SSMS option (and untick *"Turn off the SSMS built-in
  suggestion list"* in SlateGate Options).
- **First list after connecting** may show only keywords for a second or two while the schema loads.
- **Microsoft Entra (Azure AD) interactive sign-in:** schema loading can fail; suggestions then fall back to
  keywords, snippets and names found in the script.

---

## 🔒 Privacy & security

- **No telemetry, no network calls** other than to the SQL Server of the active query window.
- Schema is read with the **same login** as the active query window — SlateGate never stores credentials.
- Schema metadata is cached **in memory only** and discarded when SSMS closes or you refresh.
- The installer runs **as the current user** (`asInvoker`) — no elevation.

Found a security issue? Please open a private
[security advisory](https://github.com/Archis03007/SlateGate/security/advisories/new) rather than a public issue.

---

## 🛠️ Troubleshooting

| Problem | What to do |
|---|---|
| Something isn't working | **Extensions › SlateGate › Open Log Folder** and check today's log. |
| Suggestions only show keywords | **About SlateGate** shows the last schema loading error. Press <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>D</kbd> to retry. |
| Need more detail | Enable **Detailed logging** in Options, then reproduce the problem. |
| Installer says *already installed* | You already have that exact version — grab the [latest release](https://github.com/Archis03007/SlateGate/releases/latest). |

---

## 🏗️ Building from source

**Prerequisites:** Visual Studio 2022+ (any edition) **or** the VS Build Tools.
The Visual Studio SDK is pulled from NuGet — no extra workload needed.

```powershell
git clone https://github.com/Archis03007/SlateGate.git
cd SlateGate
.\build.ps1                          # Release build
.\build.ps1 -Configuration Debug     # Debug build
```

Output lands in `dist\`:

```text
dist/
├── SlateGate-Setup.exe      ← setup wizard (embeds the VSIX)
├── SlateGate.vsix           ← raw extension package
├── Install.cmd / Install-SlateGate.ps1
├── Uninstall.cmd / Uninstall-SlateGate.ps1
└── README.md
```

### Project layout

```text
SlateGate/
├── assets/                  logo, icons, make-assets.ps1 (regenerates icons from logo-source.png)
├── installer/               install/uninstall scripts + end-user README (copied to dist/)
├── src/
│   ├── SlateGate.Core/      lexer, formatter, completion engine, snippets, aggregates — no SSMS dependency
│   ├── SlateGate.Ssms/      the SSMS extension: commands, editor integration, grid monitor, dialogs
│   └── SlateGate.Setup/     WinForms setup wizard that embeds and installs the VSIX
├── build.ps1                one-command build
└── Directory.Build.props    single source of the product version
```

```mermaid
flowchart LR
    A[SSMS editor] -->|keystrokes| B(SlateGate.Ssms)
    B --> C{{SlateGate.Core}}
    C --> D[Lexer]
    C --> E[Formatter]
    C --> F[Completion engine]
    C --> G[Snippets]
    B -->|active connection| H[(SQL Server<br/>schema metadata)]
    B --> I[SlateGate Grid]
```

### Releasing

Releases are fully automated by [GitHub Actions](.github/workflows/release.yml):

```mermaid
flowchart LR
    A[git push to main] --> B[Build on windows-latest]
    B --> C[Stamp version<br/>MAJOR.MINOR.run#]
    C --> D[SlateGate-Setup.exe<br/>SlateGate.vsix]
    D --> E[New GitHub Release<br/>marked Latest]
```

- **Every push to `main`** builds and publishes a new release with the setup exe and VSIX attached.
  Commits that only touch Markdown files, `LICENSE` or `.gitignore` are skipped.
- **Pull requests** are built (to catch compile errors) but never released.
- **Version** = `MAJOR.MINOR` from `<SlateGateVersion>` in `Directory.Build.props` + the workflow run number as `PATCH`,
  so every release is higher than the last and the installer always offers **Update**.
  To start a new line (e.g. `1.3.x` or `2.0.x`), just change `Directory.Build.props`.
- You can also trigger a build manually from **Actions › Build & Release › Run workflow**.

Local builds use the version in `Directory.Build.props` as-is; `.\build.ps1 -Version 1.2.50` overrides it.

---

## 🤝 Contributing

Issues and pull requests are welcome!

1. Fork the repo and create a branch: `git checkout -b feature/my-idea`
2. Keep parsing/formatting logic in `SlateGate.Core` (no SSMS references there).
3. Build with `.\build.ps1` and test in SSMS 21 or 22.
4. Open a pull request describing the change and how you tested it.

---

## 📄 License

See [LICENSE](LICENSE).

<div align="center">
<br/>
<sub>Made with ☕ for everyone who lives in SSMS · by <a href="https://github.com/Archis03007">Archis03007</a></sub>
</div>
