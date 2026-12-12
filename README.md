# CasparCG DMX Bridge

Aplikacja Windows, która steruje CasparCG przez sACN (E1.31) i Art-Net. Adresowanie mediów wzorowane na Disguise d3: banki (foldery) i sloty (pliki) numerowane 001–254.

## Cel

- Sterowanie odtwarzaniem w CasparCG z pulpitu oświetleniowego (DMX over sACN / Art-Net).
- Bank = folder, Slot = plik. Numer pochodzi z prefiksu nazwy.
- Bridge działa jako klient AMCP, więc może być na innej maszynie niż Caspar.

## Konwencja nazw mediów

```
001_jakis_folder/
    001_plik.mp4
    002_plik2.mp4
002_inny_folder/
    001_kolejny_plik.mp4
    002_i_jeszcze_jeden.mp4
```

- Regex numeru: `^(\d{1,3})_` (folder i plik).
- Zakres 1–254. 0 = brak / bez zmiany. 255 zarezerwowane.
- Pliki i foldery bez prefiksu są ignorowane i oznaczone w UI.
- Zduplikowane numery to konflikt, widoczny w UI. Wygrywa pierwszy w kolejności alfabetycznej.

## Architektura

```
Pulpit (sACN / Art-Net)
        │ UDP
        ▼
┌───────────────────────────┐
│ DMX Input                 │  sACN: priorytety, multi-source
│  - sACN receiver          │  Art-Net: net/subnet/universe
│  - Art-Net receiver       │
└─────────────┬─────────────┘
              ▼
┌───────────────────────────┐
│ Layer Mapper              │  universe + adres startowy → warstwa Caspara
│  - detekcja zmian         │  debounce, wyzwalanie zboczem
└─────────────┬─────────────┘
              ▼
┌───────────────────────────┐        ┌──────────────────────┐
│ Media Index               │◄───────│ CLS (polling)        │
│  bank/slot → ścieżka      │        │ FileSystemWatcher    │
└─────────────┬─────────────┘        └──────────────────────┘
              ▼
┌───────────────────────────┐
│ AMCP Client (TCP 5250)    │  PLAY / PAUSE / STOP / CLEAR / MIXER
└─────────────┬─────────────┘
              ▼
          CasparCG
```

## Mapa kanałów v1 (na warstwę)

| Ch | Funkcja | Uwagi |
|----|---------|-------|
| 1 | Bank | 0 = bez zmiany, 1–254 |
| 2 | Slot | 0 = bez zmiany, 1–254 |
| 3 | Transport | zakresy: play / pause / stop / clear (do ustalenia) |
| 4 | Opacity | 0–255 → 0.0–1.0 |
| 5 | Volume | |
| 6 | Loop | on/off |
| 7 | Fade time | |
| 8 | Pos X | |
| 9 | Pos Y | |
| 10 | Scale | |
| 11 | Rotation | |

Jeden fixture = jedna warstwa (kanał Caspara + numer warstwy). Liczba fixture'ów konfigurowalna, każdy ma własny universe i adres startowy.

## Zachowanie

- **Trigger:** zmiana pary (bank, slot) → `PLAY`. Wyzwalanie zboczem, nie poziomem.
- **Debounce:** wartość musi być stabilna przez N ms (konfigurowalne), żeby wartości pośrednie nie odpaliły złego pliku.
- **Parametry:** `MIXER` wysyłany tylko przy zmianie wartości.
- **sACN:** obsługa priorytetów, wygrywa źródło o najwyższym priorytecie. Timeout źródła konfigurowalny.
- **Brak sygnału DMX:** zachowanie konfigurowalne (trzymaj ostatni stan / clear).

## Indeks mediów (bez ręcznego rescanu)

- Polling `CLS` co 3–5 s, diff z obecnym indeksem, atomowa podmiana.
- `FileSystemWatcher`, gdy folder mediów jest dostępny lokalnie lub przez SMB.
- Trigger na nieistniejący bank/slot → jednorazowy `CLS` i ponowna próba.
- Zmiana indeksu nie rusza aktualnie grających klipów.
- Przycisk "Rescan" w UI jako opcja awaryjna.

## Stack

- C# / .NET 8, WPF.
- sACN: biblioteka .NET (do wyboru przy implementacji, np. Haukcode.sACN).
- Art-Net: biblioteka .NET (np. Haukcode.ArtNet) albo własny parser (protokół prosty).
- AMCP: własny klient TCP (protokół tekstowy).
- Konfiguracja: JSON w `%AppData%`.
- Logi: Serilog, plik + podgląd na żywo w UI.

## Struktura repo (propozycja)

```
casparcg-dmx-bridge/
├── README.md
├── LICENSE
├── .gitignore
├── docs/
│   ├── channel-map.md
│   └── media-naming.md
├── src/
│   ├── CasparBridge.Core/        # mapper, indeks, logika triggerów
│   ├── CasparBridge.Dmx/         # sACN + Art-Net
│   ├── CasparBridge.Amcp/        # klient AMCP
│   └── CasparBridge.App/         # WPF UI
├── tests/
│   └── CasparBridge.Tests/
└── fixtures/
    └── (profil GDTF, jeśli będzie potrzebny)
```

## Roadmapa

1. Klient AMCP + parser `CLS` + indeks bank/slot (z testami na przykładowych odpowiedziach).
2. Odbiór sACN, jedna warstwa, Bank + Slot + Transport.
3. Pozostałe parametry (`MIXER`), Art-Net.
4. Wiele warstw / kanałów Caspara, konfiguracja w UI.
5. Auto-refresh indeksu (polling + watcher).
6. Eksport profilu GDTF (grandMA3), jeśli potrzebny.
7. Instalator / publikacja single-file.

## Do zweryfikowania na starcie

- [x] Format odpowiedzi `CLS` dla podfolderów: separator `/`, bez rozszerzeń, WIELKIE litery, pola rozdzielone spacjami (`"001_TEST/001_CLIP"  MOVIE  <rozmiar> <yyyyMMddHHmmss> <klatki> 1/30`). Ten sam plik w kilku formatach (`.mp4` + `.mov`) daje identyczną nazwę → konflikt slotu.
- [ ] Zachowanie `PLAY` na zajętej warstwie przy zmianie slotu (cięcie vs fade).
- [x] Wersja CasparCG: 2.5.1 (`ec38d94 Stable`). Odpowiedzi: `200` = linie danych + pusta linia, `201` = jedna linia, `202` = brak danych, `400 ERROR` + linia z echem komendy.
- [ ] Liczba kanałów i warstw do sterowania.
- [ ] Docelowy pulpit (grandMA3?) i potrzeba profilu GDTF.
- [ ] Zakresy wartości kanału Transport.
