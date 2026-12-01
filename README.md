# LG TV daljinski

Windows program za upravljanje LG OLED televizorima (webOS) preko mreže – daljinski upravljač, postavke slike i zamjena za *LG TV Companion* (paljenje/gašenje TV-a zajedno s računalom).

Testirano na **LG OLED42C5**; trebalo bi raditi i na ostalim webOS modelima iz 2024./2025. (C4, G4, C5, G5).

## Izgled

![Daljinski](screenshots/remote.jpg)

| Slika | Napredno |
|---|---|
| ![Slika](screenshots/picture.jpg) | ![Napredno](screenshots/advanced.jpg) |

| Paljenje / gašenje | Informacije |
|---|---|
| ![Paljenje / gašenje](screenshots/power.jpg) | ![Informacije](screenshots/information.jpg) |

## Mogućnosti
- **Daljinski** – strelice, OK, Natrag, Početna, glasnoća, ulazi, paljenje/gašenje (Wake-on-LAN)
- **Slika** – način slike, svjetlina, kontrast, temperatura boje, gama, gotovi profili (PC rad, Igre, Film/HDR, Noć) i vlastiti profil; automatski bira HDR/Dolby inačicu načina
- **Napredno** – mapiranje tonova (HGIG), vršna svjetlina, TruMotion, gamut, smanjenje šuma…; HDMI Deep Color, Game Optimizer, ALLM, FreeSync, QMS-VRR
- **Paljenje / gašenje** – upali TV pri pokretanju i buđenju računala, ugasi pri gašenju / restartu / spavanju (odvojeno), gašenje kad Windows ugasi zaslon, samo ako je TV na ulazu računala
- **Servis** – radi i na zaslonu za prijavu, prije prijave korisnika
- **Informacije** – rezolucija, Hz, HDR, dubina i format boje, G-Sync/VRR (NVIDIA) te stanje TV-a
- Hrvatski / English / Deutsch, svijetla/tamna tema prema Windowsima

## Zahtjevi
- Windows 10/11, .NET Framework 4.8 (već je u Windowsima)
- Microsoft Edge WebView2 Runtime (već je u Windows 11; ako nedostaje, program se otvara u jednostavnom izgledu)
- Na TV-u: **Općenito → Uređaji → Vanjski uređaji → Uključi putem Wi-Fi-ja / LAN-a**

## Izrada (build)
Potreban je [.NET SDK](https://dotnet.microsoft.com/download) (8 ili noviji) ili Visual Studio 2022.

```
dotnet build -c Release
```

Rezultat je jedna datoteka: `bin\Release\net48\LG_Daljinski.exe` (WebView2 DLL-ovi su ugrađeni u exe).

## Datoteke
| Datoteka | Sadržaj |
|---|---|
| `TvClient.cs` | webOS SSAP klijent (WebSocket, upari, naredbe, Wake-on-LAN, traženje TV-a) |
| `Manifest.cs` | manifest za uparivanje s TV-om |
| `MainForm*.cs` | prozor, bridge prema HTML sučelju, postavke slike, paljenje/gašenje |
| `TvService.cs` | Windows servis |
| `Info.cs`, `Advanced.cs` | kartice Informacije i Napredno |
| `WebUi.cs`, `web/index.html` | HTML/CSS sučelje u WebView2 |
| `Theme.cs`, `UiKit.cs` | tema i rezervno WinForms sučelje |

Postavke se spremaju u `%APPDATA%\LG Daljinski\postavke.ini`, dnevnik u `dnevnik.txt` u istoj mapi.

## Napomene
- Program nije digitalno potpisan pa ga Windows Defender ponekad označi kao sumnjiv (zbog autostarta, servisa i pretraživanja mreže). Rješenje: dodaj mapu programa u izuzeća.
- Nije službeni LG program.

## Zahvale
- [aiowebostv](https://github.com/home-assistant-libs/aiowebostv) – manifest za uparivanje
- [bscpylgtv](https://github.com/chros73/bscpylgtv) – popis postavki i luna naredbi
- [NVIDIA NVAPI](https://github.com/NVIDIA/nvapi) – G-Sync/VRR podaci

---
Made in Croatia 🇭🇷
