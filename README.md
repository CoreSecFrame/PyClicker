# PyClicker Free

PyClicker records mouse and keyboard actions and plays them back as macros. The Free edition includes global F6/F7 shortcuts, playback speed and loops, scheduled runs, and a workflow designer for macros, conditions, loops, delays, variables and switch cases.

## Download

Open [GitHub Releases](https://github.com/CoreSecFrame/PyClicker/releases) and choose the asset for your computer. Each package includes the .NET runtime.

| Platform | Release asset |
| --- | --- |
| Windows x64 | `PyClicker.-.Free.exe` |
| Linux x64 | `PyClicker-linux-x64.tar.gz` |
| Linux ARM64 | `PyClicker-linux-arm64.tar.gz` |
| macOS Intel | `PyClicker-macos-x64.zip` |
| macOS Apple Silicon | `PyClicker-macos-arm64.zip` |

- **Windows** — run the downloaded executable.
- **Linux** — extract the archive and run `./PyClicker/PyClicker` from the directory where you extracted it. Global shortcuts, recording, and playback require an X11/Xorg desktop session with the RECORD and XTEST extensions. Install `libx11-6`, `libx11-xcb1`, `libxtst6`, `libice6`, `libsm6`, and `libfontconfig1` on Debian or Ubuntu if your desktop does not already provide them. Minimize to tray requires a desktop with a StatusNotifierItem tray and `gdbus`.
- **macOS 15 or later** — unzip the package and move `PyClicker.app` to Applications. Under **System Settings → Privacy & Security**, enable **Input Monitoring** for global shortcuts and recording, and **Accessibility** for playback and window detection. Reopen PyClicker after changing Input Monitoring. Builds are ad-hoc signed. If Gatekeeper blocks a verified download, use **Open Anyway** under **Privacy & Security** after trying to open it.

To transfer existing Windows macros and workflows, copy `%APPDATA%\PyClickerRecorderFree\macros.json` and `%APPDATA%\PyClickerRecorderFree\Workflows\workflows.json` to the corresponding folders on the new machine. The base folder is `~/.config/PyClickerRecorderFree` on Linux (or `$XDG_CONFIG_HOME/PyClickerRecorderFree`) and `~/Library/Application Support/PyClickerRecorderFree` on macOS. Quit PyClicker before copying files. Mouse coordinates and shortcuts depend on your display arrangement, keyboard layout, and operating system. On Linux, F6 and F7 may also reach the focused application if another program has registered them. On macOS, grant both permissions to keep F6 and F7 from reaching the focused application.

## Build and release

- Windows Free uses WinForms in `code/pyclicker_free`. Linux and macOS use Avalonia in `code/pyclicker_desktop` and share the Free edition's macro and workflow models and workflow engine.
- Build the native Linux or macOS download with `code/pyclicker_desktop/packaging/package.sh <rid> artifacts`. Select `linux-x64`, `linux-arm64`, `osx-x64`, or `osx-arm64` and build on the corresponding operating system with the .NET 10 SDK. macOS packaging uses the system signing and bundle tools.
- **Build PyClicker Free** packages all five targets on pull requests and can also be run manually from Actions. The resulting packages are available as workflow artifacts.
- Push a new version tag in the form `vX.Y.Z-free` or `vX.Y.Z` to release PyClicker Free. **Publish PyClicker Free binaries** creates a draft, builds the tagged source, uploads all five packages and `SHA256SUMS.txt`, and publishes the draft once the files are available.
- A release or prerelease published directly on GitHub also triggers the workflow to fill in missing assets on editable releases. For manual control, run **Publish PyClicker Free binaries** from Actions with an existing Git tag. Select **Publish the draft after all files have uploaded** to publish automatically, or leave it off to prepare the draft for later.

## Website

[PyClicker on GitHub Pages](https://coresecframe.github.io/PyClicker/) is published automatically from the root of `main`. The downloads section checks public GitHub Releases and links to the latest published stable package for each platform. Existing downloads stay available while a new release is being built. Release notes and prereleases are linked through GitHub Releases.
