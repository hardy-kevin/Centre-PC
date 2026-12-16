# PC Center

[Français](README.md) · **English**

**Your Windows PC, all in one place.** Free, open source, in English and French. (Its French name is “Centre PC”.)

<a href="https://apps.microsoft.com/detail/9PP71HDT2X5S?cid=github-en&mode=direct"><img src="https://get.microsoft.com/images/en-us%20dark.svg" width="200" alt="Get PC Center from the Microsoft Store"/></a>

- **Updates**: apps, Windows, drivers, Microsoft Store and antivirus in one go; graphics card, motherboard, BIOS and microcode checked automatically.
- **Apps**: all your apps sorted into categories automatically, with instant search and a keyboard launcher (Alt + Space).
- **Desktop**: tidy up your desktop in one click, and put everything back in one click.
- **Documents**: a clear folder plan for Documents, Pictures, Music and Videos; nothing is deleted, every move can be undone.
- **Devices**: keyboard, mouse, sound, displays, drives and memory, with reversible fixes and test tools.
- **PC checkup**: health, performance, stability and temperatures, with a report you can keep or give to a technician.

The interface follows the Windows language (English for any language other than French) and can be changed in **Settings › PC Center**.

## Installation

The easiest way: install PC Center from the [Microsoft Store](https://apps.microsoft.com/detail/9PP71HDT2X5S?cid=github-en) — signed by Microsoft, no warning screen, automatic updates. Command line: `winget install 9PP71HDT2X5S`.

GitHub version:

1. Download **CentrePC.exe** from the [latest release](https://github.com/hardy-kevin/Centre-PC/releases/latest).
2. Run it and accept the installation (shortcuts + an entry in “Installed apps”).
3. If Windows shows a blue “Windows protected your PC” screen: click **More info**, then **Run anyway** (the GitHub version is not digitally signed: a signing certificate costs money and PC Center is free).

Nothing else to install: everything is in a single file (Windows 10 and 11, 64-bit).

The Store edition installs no third-party software: the processor temperature is measured only if you open HWiNFO or LibreHardwareMonitor yourself, and the “expert tools” are not included.

## Privacy

PC Center collects no personal data. To identify an unknown app, only its **name** is sent to public catalogs; this can be turned off in Settings. Anonymous feedback (errors, corrected categories) is shared **only if you say yes**, and only in countries whose data-protection rules have been reviewed. Everything works offline; only online lookups and updates wait for the connection.

Full details: [privacy policy](CONFIDENTIALITE.en.md) · [terms of use](CONDITIONS.en.md) · [professional use](USAGE-PROFESSIONNEL.en.md). The French texts are the reference versions.

## Verifying the GitHub version

Each release is built by GitHub Actions from this repository, after the automated tests, with its SHA-256 fingerprint. The author then signs that fingerprint with a key that never leaves his PC (`Catalogue/versions/`). PC Center installs an update only if the fingerprint and its signature are valid. The code is public: everything the app does can be read here.

## Deploying on several PCs

In **Settings**, use “Export settings”, rename the file `CentrePC.config.json` and place it next to `CentrePC.exe`: it is applied on first launch on each PC.

## Uninstall

Windows Settings › Installed apps › PC Center › Uninstall. Put-away icons go back to the desktop and the original icons are restored.

## Like it?

A rating on the Microsoft Store and a word to the people around you help PC Center get known. Bugs and ideas: [Issues](https://github.com/hardy-kevin/Centre-PC/issues).

## License

© 2026 Kevin Hardy — free and open-source software under the [GNU GPL version 3](LICENSE): anyone can use it (including professionally), study it, modify it and share it; any modified version that is distributed must stay free, under the same license, with its source code.

## For developers

C# / WPF / .NET 8. Build: `dotnet publish -c Release -o publish`. Tests: `dotnet test Tests\CentrePC.Tests`. Interface texts: `Langues/fr.json` (reference) and `Langues/en.json`.
