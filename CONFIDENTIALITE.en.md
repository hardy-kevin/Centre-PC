# Privacy

*Version of January 1, 2027 (“Your opinion”: favorite feature and improvements you are interested in, chosen from lists; errors: names of .NET functions when the error goes through no PC Center function). Previous version, December 21, 2026: PC behavior, opening apps at startup and freeing up space, what is kept on the PC. Before that, December 15, 2026: age range reported by Windows, kept in memory only; list of feedback countries corrected. English translation of `CONFIDENTIALITE.md`, which is the reference text.*

**PC Center collects no personal data.** Your settings, history, logs and reports stay on your PC. Two things are offered **only if you accept**: online search for unknown apps and anonymous feedback (see below). Both questions are asked the first time PC Center opens, nothing is checked in advance, and declining removes no feature.

## What leaves your PC, and why

| When | To whom | What | How to turn it off |
|---|---|---|---|
| Sorting of unrecognized apps, **if you accepted it** (or if you click “Identify online”) | Public catalogs: winget, Flathub, Steam, Google Play, Wikidata, GitHub; the app's website when the program indicates one | **Only the name of the app** searched for (search repeated at most every 30 days if nothing was found, every 180 days otherwise, 25 apps at most at a time). Never searched: a name containing a personal name (see below), an e-mail or web address, a document, a personal script, an app whose name reveals health, religion, sex life or trade union membership | Answer “No” on the welcome screen, or Settings › Automatic sorting › uncheck “Identify unknown apps online” |
| Sorting corrections (signed catalog: categories, keywords, organizations recognized in documents, known publishers) | GitHub | No data (simply reading a public file, at most once a day) | Settings › Automatic sorting › uncheck “Receive sorting corrections” |
| Lists of first names and last names (Insee, Wikidata, US census), which prevent a personal name from being sent in feedback | GitHub | No data (simply reading a signed public file, at most once a month) | Not needed: the list built into PC Center is enough; without a valid list, no app name, publisher or keyword is sent |
| Check for a new version of PC Center | GitHub (Microsoft Store version: the Microsoft Store) | No data (simply reading the releases page) | Settings › Version › uncheck “Check for and install new versions automatically” (Microsoft Store version: turn off “App updates” in the Store settings) |
| Updates | Windows Update, winget, software publishers | What these services require to provide an update | Do not start a search for updates; turn off the daily check in Settings |
| Connection check | Microsoft (Windows test address) | No data | — |
| “Internet speed” test | Cloudflare | Test data without content | Do not run this test |
| Links to a manufacturer's support | The manufacturer's website, in your browser | The motherboard model; for Dell and Lenovo, the PC's serial number | Do not click the link |
| Installing a tool at your request, for a test or a PC behavior watch (HWiNFO, LibreHardwareMonitor and its PawnIO driver, CPU-Z…); GitHub version only | winget, GitHub and the tool's publisher | Downloading the software | Do not check processor temperature measurement; do not use the expert tools |

As with any Internet access, these services see your IP address.

## What stays on your PC

- Settings, log and tidied-up icons: `Documents\Centre PC\<PC name>` (one folder per PC). Disposable cache: `%LOCALAPPDATA%\CentrePC\Cache`. The log keeps nothing longer than 90 days. If your Documents folder is synced (OneDrive…), these files are synced too, by your sync service.
- Acceptance of the terms of use (version and date) and your choices on first opening: in `config.json`, on your PC only.
- Starting with Windows, if you chose it: a “PC Center” entry in Windows startup apps (the “Run” key of your session, or a startup task for the Microsoft Store version), removed if you uncheck the option.
- Age range reported by Windows (“under 10”, “10-12”…; Microsoft accounts only): PC Center asks Windows for it each time it starts, as California's age signal law requires. It stays in memory while PC Center is open: it is never saved or sent, and never appears in a setting, log, report or feedback. Its only use: if Windows reports an age under 13, no online search is made during the session. If Windows gives no age range (local account, privacy setting, older Windows), nothing changes.
- Reading documents to suggest a name (tidying plan): the text is read on your PC by Windows text recognition; it is neither saved nor sent.
- Checkup reports and snapshots: `Documents\Centre PC\Bilans`. They contain the PC name, the hardware, the list of installed software and updates: **read them again before passing them on**.
- Screenshots: your Pictures screenshots folder and the clipboard.
- PC behavior, only during a watch you start: a summary per day and per activity (name of the app in the foreground, temperatures, fan speed, processor, memory, disk and graphics card load, time taken by drivers, drive temperature, Windows background tasks (updates, antivirus, indexing, OneDrive sync: only these categories, no other program), slowdowns, mains or battery and Windows power mode, and for each session of 10 minutes or more: temperature reached, time to warm up and to cool down), and a timeline (one point every 10 seconds: time, activity, temperatures, fans, load, power, throttling), as well as your choices for the suggested fan curve (feedback, date applied), in `%LOCALAPPDATA%\CentrePC\Comportement`. No content, no keystrokes, no screenshots. Kept 60 days at most; "Erase measurements" deletes everything.
- Opening apps when Windows starts, if you set it up: the chosen apps, and the position and size of their window, in `config.json`.
- Free up space: nothing is deleted without your confirmation. Files you choose go to the Recycle Bin (recoverable); useless temporary files you agree to clean are permanently deleted. For duplicate files you decide to keep all copies of, only a fingerprint of their content is noted in `config.json` (never their name), so they are no longer suggested. For a downloaded installer, PC Center reads on the PC the source site (mark set by Windows) and the signature, to show them to you; nothing is kept or sent ("Let me know when an installer is downloaded" can be unchecked). PC Center also keeps a history of your drives' space (free space once a day, and the size of each category and of your folders when you open "Free up space"; never a file name or path) in `%LOCALAPPDATA%\CentrePC\Stockage`, 400 days at most, to tell you what grew and when the drive will be full at this rate.

Uninstalling PC Center deletes neither your documents, nor your reports, nor your screenshots.

## Feedback (optional)

The first time PC Center opens (or when the terms of use change), PC Center asks whether you agree to share anonymous feedback: you answer “Yes” or “No thanks”, **nothing is chosen in advance, and declining removes no feature.** You can change your choice at any time in Settings › “Help improve PC Center”.

What is recorded, only after your agreement:

| Feedback | Content |
|---|---|
| Error encountered by PC Center | Type of error, current step, message, names of the PC Center functions involved (if the error arises entirely within Windows or .NET: names of the first 4 .NET functions involved, never a file path) |
| Category corrected by hand | Name of the software and its publisher, category chosen and category suggested before |
| Installed software left without a category | Name of the software and its publisher, once per software |
| Software present | Name of the software, publisher and category given by PC Center, once per software (not a daily inventory) |
| App group made or undone by hand | The action, the software involved, the folder name only if it is common (“Games”, “Office”), otherwise “custom” |
| Keyword added to a category | The word, only if it appears in the name or publisher of installed software; the category if it is an original category, otherwise “custom” |
| Document renamed in the tidying plan | File or folder, extension, document type before and after (known list: bill, ticket…), suggested name used, corrected or ignored, organization and date kept or not, tidied up or not. **Never the name** |
| Folder created or added to the tree | Main folder (Documents, Pictures…), depth, common names only (others become “other”), for an added folder: types of files it contains (extensions and counts) |
| Quick access keyboard shortcut | The keys chosen and whether a shortcut had to be freed |
| “Your opinion”: favorite feature | The choice from a fixed list (for example “desktop”), sent again once a month while it is kept. **Never any typed text** |
| “Your opinion”: planned improvement you are interested in | The improvement's identifier in the published list (for example “recherche-fichiers”) and “yes”, or “no” when you untick it, sent again once a month while it is kept |

“Software” means here: a program installed in the Windows program folders or a Microsoft Store app, under the name given by its publisher. Never a script, a document, a shortcut to a website, a web or Android app, a program kept in your personal folders or a shortcut you renamed.

Each feedback item also carries the day (without the time), the version of PC Center and that of Windows.

Software whose name or publisher reveals sensitive data (health, religion, sex life or sexual orientation, trade union membership) is never mentioned, neither in feedback nor in an online search; the receiving service checks this again. The same goes for a place name (an app called “Nantes” or “Brest City Hall” would say where you live), checked against the list of French municipalities and world cities with more than 50,000 inhabitants.

What is never recorded: a first name followed or preceded by a last name (checked against the Insee lists, completed with first and last names from around the world from Wikidata and the US census, in the Latin alphabet and in other writing systems: Cyrillic, Greek, Arabic, Hebrew, Indian scripts, Chinese, Japanese, Korean…; an app name, publisher or keyword containing one is not sent, and in an error message the name becomes “%NOM%”; the receiving service performs the same check). The following are treated the same way, even when absent from the lists: an initial followed by a name (“J. Smith”), a first name at the end of a name (“Photos of Leah”) or in the possessive (“Emma's Photos”), a last name after “family” (“Martin family accounts”), a Chinese name of two or three characters starting with a common family name, a publisher of two or three words shaped like a personal name, and a publisher written in a script other than the Latin alphabet, except known publishers: its name is not sent, even if this means leaving out a company name as a precaution; the name or content of your files, the name of a folder, category or group you invented, personal folders, user name, PC name, e-mail addresses. When in doubt, nothing is recorded. File paths are removed before anything is recorded; only those of Windows and installed programs are kept. Technical identifiers are removed from error messages, on the PC and then by the service: IP and MAC addresses, your Windows account identifier, device or disk identifiers; of a web address, only the site is kept. Numbers and details that identify a person are removed in the same way: phone number, postal address, IBAN, bank card number, social security number and any other long number (customer, contract…). A software name, publisher or keyword containing one is not sent.

- **You see everything**: “See what would be sent” opens the queue (`retours.json` in `Documents\Centre PC\<PC name>`), exactly as it would be sent.
- **You delete everything**: “Delete all” empties the queue. Unchecking the box in Settings withdraws your agreement: the queue and identifiers are deleted from the PC, and PC Center immediately asks the service to delete everything already sent (without a connection, the request is repeated at the next startup, until confirmed). Feedback that is never sent is forgotten after 90 days.
- **What is done with feedback**: only totals over at least 3 different installations are used to improve sorting and suggested names; these totals (software names, categories, keywords) may be published in the public catalog of the GitHub repository. Error messages are never published. No feedback is sold or passed on to any third party other than the host.
- **Countries**: feedback is only offered in countries whose data protection rules have been checked: European Union and European Economic Area (overseas departments, regions and territories included), Switzerland, Canada, Bermuda and the Cayman Islands. The country is the one set in Windows, read on the PC only and never sent. Elsewhere, PC Center works normally, without feedback; if the Windows country changes to a country not covered, the agreement is withdrawn and deletion of what had been sent is requested.
- **Sending**: at most once a day, if you accepted, over an encrypted connection (HTTPS) to a service run by the author and hosted by Cloudflare (`centre-pc-retours.centre-pc.workers.dev`). This service does not keep the IP address, accepts only the fields described above and deletes data after 90 days. The host also keeps a technical history of the database for 7 days, to repair it in case of an incident: feedback deleted, at your request or after 90 days, disappears from it at most 7 days later. Copies of the database made by the author for maintenance stay on his PC, are never published and are deleted after 7 days at most. Its code is public (`Serveur` folder of the repository). Once sent, feedback is removed from the queue.
- **Identifier**: a random identifier, unrelated to you or your PC, renewed every month, is used only to avoid duplicates and to delete your feedback if you ask. The identifiers of the previous three months stay on your PC only, so that deletion covers the whole retention period.

## Controller, legal basis and your rights

- **Data controller**: Kevin Hardy, author of PC Center, in a personal capacity. Contact: centrepc.confidentialite@gmail.com.
- **Legal basis**: your consent, for online search as for feedback (General Data Protection Regulation, article 6, and the French Data Protection Act, article 82, for information read on your PC). You withdraw it at any time in Settings, as easily as you gave it.
- **Host (processor)**: Cloudflare, Inc., for the feedback service. Feedback is stored in a database restricted to the European Union. As Cloudflare is an American company, any access from the United States is covered by the EU–US Data Privacy Framework, under which Cloudflare is certified.
- **Retention**: 90 days for feedback, on the service as in the PC's queue. Totals published in the catalog (software names, categories, keywords, seen on at least 3 installations) relate to no one and are kept.
- **No profiling**: no automated decision about you, no advertising, no sale or transfer of data.
- **Your rights**: access, rectification, erasure, restriction, objection and withdrawal of consent. The author cannot link any feedback to a person: the `FeedbackInstallId` identifier in the `config.json` file (in `Documents\Centre PC\<PC name>`) is the only way to find yours. The simplest is to uncheck “Help improve PC Center”: deletion is requested automatically. Otherwise, write to centrepc.confidentialite@gmail.com.
- **Complaint**: you can contact the CNIL (cnil.fr) or the data protection authority of your country.

## Contact

If you have not accepted anonymous feedback, the author holds no data about you.

- **Personal data** (question, access, erasure, objection): **centrepc.confidentialite@gmail.com**. You can include your `FeedbackInstallId` identifier: it is used only to handle your request.
- **Other questions**: the “Issues” page of the project's GitHub repository. This page is public: never post your identifier there.
