**Languages: [English](README.md) | [Русский](README.ru.md)**

# MP3 Title Sorter

A small GUI utility for Windows 10/11 that puts MP3 audiobook title tags and file names in order. It helps when a player (for example, VLC on iPhone) sorts chapters by the title tag, while the tags do not match the file names and end up in the wrong order.

![Write to MP3 title mode](docs/screenshot-title.png)

## Features

- **Two directions**
  - **Write to MP3 title** — change the ID3 title (`TIT2`) using the file name or an ordinal number;
  - **Rename files from title** — rename MP3 files using the title tag or an ordinal number.
- **Prefix source:** file name / title tag or ordinal number (`01`, `02`, … with a configurable starting number and number of digits).
- **Prepend or replace:** prepend a prefix through a configurable separator, or fully replace the title or file name.
- **Live preview:** the table shows the current and new value for every file, the status, and a summary counter before anything is changed.
- **Batch processing:** drag and drop files or folders into the window, choose files or a folder, optionally scan subfolders recursively.
- **Natural sorting:** `Chapter 2` comes before `Chapter 10`; the order of rows can be changed with the Up / Down buttons.
- **Idempotency guard:** files whose value already starts with the prefix can be skipped.
- **Safe renaming:** characters invalid in Windows are replaced with `_`, reserved names (`CON`, `PRN`, `AUX`, `NUL`, `COM1`…`COM9`, `LPT1`…`LPT9`) get a leading `_`, trailing dots and spaces are removed, and empty titles are skipped. Name collisions get a ` (2)`, ` (3)`, etc. suffix. Renaming is performed in two phases, so cyclic swaps (`x → y`, `y → x`) work correctly.
- **Careful tag handling:** supports ID3v2.2, ID3v2.3, and ID3v2.4 (UTF-16, UTF-8, CP1251); all other tag frames and embedded cover art are preserved and only the title is changed.
- **Backups:** optional `.bak` copies next to each file when modifying tags.
- **No external dependencies:** one executable, built with the C# compiler included in .NET Framework 4.x.

![Rename files from title mode](docs/screenshot-files.png)

## How to use

1. Run `Mp3TitleSorter.exe`.
2. Drag MP3 files or folders into the window, or click “Добавить файлы…” / “Добавить папку…” ("Add files…" / "Add folder…").
3. Choose a direction:
   - **записать в заголовок MP3** ("write to MP3 title") — the title tag will start with the file name or ordinal number;
   - **переименовать файлы по заголовку** ("rename files from title") — files will receive names based on the tag title or ordinal number.
4. Optionally enable “Заменить заголовок полностью” / “Заменить имя файла полностью” ("Replace title completely" / "Replace file name completely"), change the separator, starting number, digit count, or enable backups.
5. Check the new-value column and click “Применить к файлам” ("Apply to files").

The interface is in Russian; the screenshots show the actual UI.

### Examples

| Task | Settings | Result |
| --- | --- | --- |
| Order chapters by file name | Write to MP3 title → file name → prepend | `Глава 1.mp3` with title “Начало” → title `Глава 1 - Начало` |
| Replace the title with the file name completely | Write to MP3 title → file name → replace completely | `01.mp3` with any title → title `01` |
| Number the titles | Write to MP3 title → ordinal number → start 1, 2 digits | titles `01 - …`, `02 - …`, `03 - …` |
| Name files after chapters | Rename files from title → title tag → replace completely | `track01.mp3` with title “Глава 1. Начало” → `Глава 1. Начало.mp3` |
| Add a number to file names | Rename files from title → ordinal number → prepend | `aaa.mp3` → `01 - aaa.mp3` |

## Limitations and details

- Only files with the `.mp3` extension are processed (case-insensitive). Other files are skipped.
- When editing a tag, only the `TIT2` frame of ID3v2 is updated. Other ID3v2 frames and cover art are preserved unchanged. The ID3v1 tag is not modified: players prioritize ID3v2 over ID3v1.
- Compressed or encrypted `TIT2` frames (rare) are not decoded and are displayed as an empty title.
- Renaming does not change MP3 contents or tags. The resulting full path is limited to 259 characters; overly long names are shortened gracefully.
- Files locked by other programs or marked read-only are left untouched; the utility reports an error for each such file and continues processing the rest.
- Requires Windows 10/11 with .NET Framework 4.8 (included with the OS). No installation required.

## Build

Requires Windows with the C# compiler from .NET Framework 4.x (`csc.exe`). No additional packages are needed.

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

The resulting executable is written to `dist\Mp3TitleSorter.exe`.

A GitHub Actions build is configured in `.github/workflows/build.yml`: pushes and pull requests produce the `Mp3TitleSorter-windows` artifact, and pushing a tag matching `v*` attaches the executable to a GitHub Release.

```powershell
git tag v2.0.0
git push origin v2.0.0
```

## Project structure

```text
Mp3TitleSorter/
├─ .github/workflows/build.yml   # CI build and tag-based release
├─ docs/                         # screenshots for the README
├─ src/Mp3TitleSorter.cs         # source code (WinForms + ID3v2)
├─ build.ps1                     # build via the built-in csc.exe
├─ .gitignore
├─ LICENSE                       # MIT
├─ README.md                     # English documentation (primary)
└─ README.ru.md                  # Russian documentation
```

## License

[MIT](LICENSE) © 2026 MP3 Title Sorter contributors
