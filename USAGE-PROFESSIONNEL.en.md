# Using PC Center in a professional activity

*Version of November 22, 2026. This document is for information; it does not replace legal advice. English translation of `USAGE-PROFESSIONNEL.md`, which is the reference text.*

**PC Center itself is free for everyone, professionals included** (GNU GPL version 3 license): repair, PC building, workshop, company. No fee, no registration.

Here is what you need to have in order.

## 1. Third-party software licenses

PC Center can temporarily install tools from other publishers. Their license applies to you, even for a few minutes.

| Tool | Role in PC Center | For professional use |
|---|---|---|
| **HWiNFO** (REALiX) | Processor, VRM and SSD temperature, fans during tests | **HWiNFO Pro license required.** The free version is for non-commercial use only (14-day evaluation in a company, according to its manual). |
| **LibreHardwareMonitor** | Alternative to HWiNFO | Open-source software (MPL 2.0): usable. Open it yourself; PC Center reads its measurements automatically. Its PawnIO driver is rejected by some game anti-cheat systems. |
| **CrystalDiskInfo, CrystalDiskMark** | Expert tools | Standard editions published as open-source software (MIT license): usable; check the license shown during installation. |
| **CPU-Z** (CPUID), **GPU-Z** (TechPowerUp) | Expert tools | Free; **check their current terms** on the publisher's website before commercial use. |

Without HWiNFO or LibreHardwareMonitor, the tests still work: full graphics card, processor throttling, stability. Processor and VRM temperature and fans are missing, and the stability test is then limited to 30 minutes.

## 2. At a customer's

- **Customer's agreement** before a checkup: the tests load the computer to the maximum for several minutes up to two hours.
- **Backup**: make sure one exists before any intervention.
- **Report**: it contains the PC name, all installed software and Windows fixes. It is the customer's data: send it only to them, or with their agreement. Delete from your equipment the reports you no longer need.
- **Personal data (GDPR)**: if you keep reports that identify a person, you are responsible for that processing (informing the customer, retention period, security).
- **Terms, online search and anonymous feedback**: when it first opens, PC Center asks to accept its terms and to answer two questions: online search for unknown apps and anonymous feedback. On a customer's PC, let them answer themselves, or decline both on their behalf if you lack their explicit agreement.
- **Temporary tools**: PC Center uninstalls what it installed. Check this at the end of the intervention (Settings › Apps).

## 3. Your responsibility as a professional

PC Center is provided without warranty (see the terms of use). The diagnosis and conclusions given to the customer remain yours: the measurements help decide, they do not replace your judgment. The GFLOPS / TFLOPS values and the “stability” of the graphics test are specific to PC Center; they are not 3DMark or OCCT scores.

## 4. Redistribution

You can install PC Center on your customers' computers and leave it there. If you distribute a **modified** version, the GPL license requires you to provide its source code under the same license.
