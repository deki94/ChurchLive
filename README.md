# ChurchLive – MVP (Fáza 1)

Prepínanie kamier cez ATEM Mini Pro a stream programu z ATEM USB na YouTube.
Návrh architektúry: https://claude.ai/artifact/6gzKDZmDMEQ3RBnnmbnEcT

## Čo MVP vie

- **Prepínanie kamier** cez ATEM SDK: klik na kameru = náhľad, STRIH (medzerník), PRECHOD (Enter) s časom 0,5–2 s,
  „Priamy strih" (klik na kameru ju hneď dá do programu), klávesy 1–4. Tally (červená program, zelená náhľad).
- **Stream na YouTube**: ATEM USB (webkamera) + zvuk → H.264 + AAC → RTMPS. Enkodér sa vyberá automaticky
  podľa PC: Intel QuickSync → NVIDIA NVENC → AMD AMF → Windows Media Foundation → OpenH264.
- **Spoľahlivosť**
  - Engine (stream) je samostatný proces. Zavretie alebo pád okna stream nezastaví; okno sa po spustení znova pripojí.
  - Pád enginu: UI ho do ~3 s spustí znova a stream sa sám obnoví.
  - Výpadok siete / YouTube: opakované pripojenie po 2, 4, 8, 16, 30 s.
  - Zaseknutý výstup (10 s bez dát): automatický reštart pipeline.
  - Chýba ATEM USB obraz: stream beží ďalej s náhradným obrazom „Prenos bude pokračovať o chvíľu“, každú minútu skúsi ATEM znova.
  - Chýba zvukové zariadenie: stream beží s tichom, každú minútu skúsi zvuk znova.
  - Odpojený ATEM (sieť): UI ukáže červený stav a každé 2 s sa pripája znova; stream to neovplyvní.
- Vzhľad podľa návrhu z Gemini (`design/ui-reference-gemini.png`, výsledok: `design/churchlive-ui-avalonia.png`).
  Panely PTZ, ChurchSlide a Zvuk sú zatiaľ len na svojom mieste a ožijú vo fázach 2–4.

## Platformy

Cieľ je **Windows 11**. UI je v [Avalonia](https://avaloniaui.net/) (MIT), takže rovnaký kód pôjde neskôr aj na macOS;
video engine (GStreamer) je tiež multiplatformový. Pre Mac bude treba doplniť ATEM SDK pre macOS,
ukladanie kľúča do Keychain a zdroje videa/zvuku pre macOS. iPad/iOS bude samostatné diaľkové ovládanie cez sieť.

## Inštalácia na testovanie (bez buildu)

Každá zmena na GitHube automaticky vytvorí inštalátor:
https://github.com/deki94/ChurchLive/releases/latest → stiahni `ChurchLive-Setup-….exe` a spusti.

1. GStreamer netreba inštalovať zvlášť: inštalátor ChurchLive obsahuje vlastnú kópiu (bez GPL pluginov)
   a engine používa vždy ju, nezávisle od iných inštalácií GStreameru na PC.
2. Nainštaluj **ATEM Software Control** (ovládač ATEMu).
3. Spusti ChurchLive. Inštalátor z GitHubu zatiaľ ovláda ATEM len cez **simulátor** (ATEM SDK sa na GitHub
   build serveri nedá nainštalovať); s reálnym ATEM ho spustíš buildom podľa návodu nižšie.

Konfigurácia, logy a stav sú v `C:\ProgramData\ChurchLive`.

## Čo treba nainštalovať na vývoj (Windows 11, 64-bit)

| Čo | Prečo | Odkiaľ |
| --- | --- | --- |
| .NET 10 SDK (alebo Visual Studio 2026 / JetBrains Rider) | build a beh appky | https://dotnet.microsoft.com/download |
| GStreamer 1.28, **MSVC 64-bit runtime**, inštalácia **Complete** (len na vývoj; inštalátor ho pribaľuje) | video engine | https://gstreamer.freedesktop.org/download/ |
| ATEM Software Control (najnovší) | ovládač a COM knižnica ATEM SDK | https://www.blackmagicdesign.com/support |

Engine hľadá GStreamer najprv v podpriečinku `gstreamer` vedľa seba (tak je to v inštalácii), potom podľa premennej
`GSTREAMER_1_0_ROOT_MSVC_X86_64` a v štandardných priečinkoch (`C:\Program Files\gstreamer\1.0\msvc_x86_64`,
`%LOCALAPPDATA%\Programs\gstreamer\1.0\msvc_x86_64`), takže po inštalácii nie je potrebné odhlásenie ani reštart.
Visual Studio netreba: skript pre ATEM SDK si vystačí s Windows PowerShell.

## Build

```powershell
# 1) jednorazovo: .NET obal pre ATEM SDK (bez neho appka beží so simulátorom ATEM)
powershell -ExecutionPolicy Bypass -File tools\gen-atem-interop.ps1

# 2) build (prvý build po vygenerovaní ATEM obalu s --no-incremental, aby sa použil skutočný ATEM namiesto simulátora)
dotnet build ChurchLive.slnx -c Release --no-incremental

# 3) spustenie
src\ChurchLive.App\bin\Release\net10.0-windows\ChurchLive.exe
```

Alebo na spustenie priamo zo zdrojákov: `dotnet run --project src\ChurchLive.App -f net10.0-windows`.

Ak `gen-atem-interop.ps1` nenájde `BMDSwitcherAPI64.dll`, zadaj cestu ručne:
`tools\gen-atem-interop.ps1 -ApiDll "C:\...\BMDSwitcherAPI64.dll"`.

## Prvé nastavenie

Konfigurácia je v `C:\ProgramData\ChurchLive\churchlive.json` (vytvorí sa pri prvom spustení, vzor je v
`config\churchlive.sample.json`). Súbor sa dá skopírovať na iný počítač; kľúč streamu treba zadať znova,
lebo je šifrovaný pre daný PC.

1. `atem.address` – IP adresa ATEM (ATEM Software Control → Nastavenia siete). Pre vývoj bez ATEM: `"useSimulator": true`.
2. `engine.videoDeviceName` – názov ATEM webkamery. Zisti ho príkazom
   `gst-device-monitor-1.0 Video/Source` (riadok `name`).
3. `engine.audioDeviceId` – prázdne = predvolené nahrávacie zariadenie. Pre ATEM USB audio
   spusti `gst-device-monitor-1.0 Audio/Source` a skopíruj hodnotu `device.id` zariadenia ATEM.
4. `cameras` – názvy kamier na tlačidlách (druhý riadok sa berie z názvu vstupu v ATEM).
5. V appke ikonka ozubeného kolieska alebo „Kľúče streamu“ → server a kľúč YouTube. Kľúč sa uloží
   šifrovane (Windows DPAPI) a nikdy sa nezobrazí ani nezapíše do logu.

Zmena konfigurácie enginu sa prejaví pri ďalšom štarte streamu.

## Test bez internetu

```powershell
cd src\ChurchLive.App\bin\Release\net10.0-windows
ChurchLive.Engine.exe --output file:C:/temp/test.flv --start
```

Nahrá 1:1 to, čo by išlo na YouTube, do súboru (Ctrl+C ukončí). Log ukáže, ktorý enkodér sa vybral.

## Ovládanie z klávesnice

| Kláves | Akcia |
| --- | --- |
| 1–4 | kamera do náhľadu (pri „Priamy strih“ rovno do programu) |
| Medzerník | STRIH |
| Enter | PRECHOD (mix) |

Tlačidlá nikdy nedostanú fokus klávesnice, takže medzerník nikdy „nestlačí“ naposledy kliknuté tlačidlo (napr. Zastaviť stream).

## Logy

`C:\ProgramData\ChurchLive\logs\app-YYYYMMDD.log` a `engine-YYYYMMDD.log` (14 dní). Pri probléme po bohoslužbe pošli tieto súbory.

## Štruktúra

| Projekt | Úloha |
| --- | --- |
| `ChurchLive.App` | UI v Avalonia (proces `ChurchLive.exe`), spúšťa a stráži engine |
| `ChurchLive.Engine` | samostatný proces so streamom (GStreamer cez tenkú P/Invoke vrstvu) |
| `ChurchLive.Core` | služba ATEM s reconnectom, simulátor ATEM, supervisor enginu |
| `ChurchLive.Atem` | implementácia ATEM cez Blackmagic SDK pre Windows (COM na vlastnom STA vlákne) |
| `ChurchLive.Shared` | konfigurácia, IPC (named pipe, JSON riadky), logovanie, šifrovanie kľúčov |

## Čo ešte nebolo overené na Windows

Kód bol zostavený a otestovaný v cloudovom prostredí bez Windows: engine (náhradný obraz → OpenH264 → FLV),
pád a obnova enginu so samočinným pokračovaním streamu, ovládanie simulátora ATEM a vykreslenie okna
(`design/churchlive-ui-avalonia.png`). Na Windows 11 treba pri prvom spustení overiť:

- ATEM SDK: názvy metód v interop knižnici (`GetProgramInput`, `PerformAutoTransition`…) podľa verzie SDK 11.0.2;
- názvy vlastností Windows enkodérov (`qsvh264enc`, `nvd3d11h264enc`, `amfh264enc`, `mfh264enc`) – ak niektorý
  zlyhá, engine ho sám preskočí a skúsi ďalší; v logu uvidíš prečo;
- správanie okna na Windows (DPI, maximalizácia, klávesové skratky).

## Licencie

GStreamer (LGPL-2.1, dynamicky linkovaný a pribalený v nezmenenej podobe; build odstraňuje GPL pluginy ako x264,
licencie sú v `gstreamer\share\licenses`), OpenH264 (BSD),
ATEM Switchers SDK (licencia Blackmagic, vyžaduje ATEM Software Control), Avalonia, CommunityToolkit.Mvvm a Serilog (MIT / Apache 2.0).
Podrobnosti v návrhu architektúry, sekcia Licencie.
