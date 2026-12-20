# 🟩 XisoGUI  
**A simple Windows GUI to extract Xbox & Xbox 360 ISOs — no external tools needed.**

![screenshot](docs/screenshot.png)  


---

## 🎯 Overview
**XisoGUI** is a lightweight Windows Forms application for extracting Xbox and Xbox 360 ISO images. The extraction engine is a built-in C# port of the extract logic of [`extract-xiso`](https://github.com/XboxDev/extract-xiso), so no separate `extract-xiso.exe` is required.

It automates ISO extraction, multi-disc grouping, duplicate checks, and destination management — perfect for batch-extracting Xbox or Xbox 360 game images to folders.

---

## ✨ Features

| Category | Description |
|-----------|-------------|
| 💿 **ISO Extraction** | Batch extract `.iso` and `.xiso` files with the built-in extractor. |
| 🎮 **Xbox & Xbox 360** | Supports XISO, Xbox XGD1 (redump) and Xbox 360 XGD2/XGD3 full dumps. |
| 📊 **Progress** | Progress bar per ISO; **Stop** cancels cleanly. |
| 🔍 **Format Detection** | Shows the format (Xbox / Xbox 360) and size of every ISO; files that aren't Xbox ISOs are marked and left unchecked. |
| 🗂️ **Disc Grouping** | Detects “Disc 1”, “Disc 2”, etc. and extracts into `Game\Disc N` subfolders. Labels after the disc number (e.g. `(Install)` / `(Play)`) don't split a game. |
| 📂 **Drag & Drop** | Drop ISO files or whole folders (subfolders are searched) onto the list. |
| 🚫 **Skip Duplicates** | Prevents the same ISO from being added multiple times. |
| 🔘 **Checkbox Control** | Check only the games you want to extract. |
| 🧾 **Continue / Stop on Error** | Choose whether the queue stops or continues after errors. |
| ⚙️ **Overwrite Prompt** | When a target folder exists: **Overwrite**, **Overwrite all**, **Skip**, **Skip all** or **Stop**. |
| 🛡️ **Safe by default** | Free-space check before extracting; incomplete/damaged ISOs are reported as warnings and never deleted; "Move ISO to Recycle Bin" uses the Recycle Bin, not permanent deletion. |
| 💾 **Remembers Settings** | Output folder, options and window position are kept between sessions. |
| 📁 **Open Output Folder** | Quickly open the extraction directory. |
| ✅ **Check All / Uncheck All** | Fast selection toggles for large ISO lists. |
| 🪶 **Portable** | Runs as a single self-contained `.exe` — no installation required. |

---

## 🖥️ Requirements
- Windows 10 or later

---

## 🚀 Usage

1. **Launch `XisoGUI.exe`**
2. **Add ISOs**: **Add files...**, **Add from folder...**, or drag files/folders onto the list
3. **Set the output folder** (leave empty to extract next to each ISO)
4. *(Optional)* Toggle options:
   - `-s` Skip `$SystemUpdate`
   - `-v` Verbose output (log every file)
   - “Group multi-disc ISOs”
   - “Continue on error”
   - “Move ISO to Recycle Bin after successful extraction” (not remembered between sessions, on purpose)
5. **Click Run**: each game is extracted to `<output>\<ISO name>`
6. If a folder already exists, choose **Overwrite**, **Overwrite all**, **Skip**, **Skip all** or **Stop**

---

## 📦 Building from source

```bash
git clone https://github.com/TheRealNextria/XisoGUI.git
cd XisoGUI
dotnet publish -c Release -r win-x64
```

Output (a single `XisoGUI.exe`) will be in:

```
bin\Release\net8.0-windows\win-x64\publish\
```

---

## 🧠 Notes

- Works with both **original Xbox** and **Xbox 360** ISOs.  
- Extraction uses the same logic as the official `extract-xiso` tool — no content modification.  
- Folder naming and disc grouping use pattern detection for `Disc`, `DVD`, `CD`, etc.  
- Settings are stored in `%AppData%\XisoGUI\settings.json`; unexpected errors are logged to `%AppData%\XisoGUI\error.log`.  

---

## 🛠️ Credits

- Extraction logic ported from [XboxDev / extract-xiso](https://github.com/XboxDev/extract-xiso)  
- GUI by Nextria
- Icon design by ChatGPT + Xbox-themed vector set

---

## 📜 License

MIT License — see [`LICENSE`](LICENSE) for details.
