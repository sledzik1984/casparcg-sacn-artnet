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
| 3 | Transport | 0–9 bez zmiany · 10–49 play · 50–89 pause · 90–129 stop · 130–169 clear · 170–255 zarezerwowane (bez zmiany) |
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

- **Debounce:** bank, slot i strefa transportu muszą być razem stabilne przez N ms (`debounceMs`, domyślnie 100), żeby wartości pośrednie nie odpaliły złego pliku.
- **Wyzwalanie zboczem:** akcja tylko przy zmianie; bank/slot 0 i transport „bez zmiany” zachowują poprzednią wartość.
- **Nowy klip (zmiana banku/slotu):**
  - transport = play → `PLAY k-w "klip"` (cięcie),
  - transport = pause → `LOAD k-w "klip"` (zamrożona pierwsza klatka),
  - stop / clear / jeszcze nieustawiony → `LOADBG k-w "klip"` (gotowy w tle, niewidoczny).
- **Transport:**
  - → play: `RESUME`, gdy ten klip jest zapauzowany; `PLAY k-w` (tło → przód), gdy czeka w tle; inaczej `PLAY k-w "klip"`,
  - → pause: `PAUSE` (tylko gdy gra),
  - → stop: `STOP`,
  - → clear: `CLEAR`.
- Bridge śledzi stan warstwy, który sam ustawił. Nie odczytuje go z Caspara, więc ręczne zmiany na tej warstwie mogą go rozsynchronizować.
- Komendy wygenerowane bez połączenia z Casparem są odrzucane (nie kolejkowane), połączenie jest ponawiane co 2 s.
- **Parametry:** `MIXER` wysyłany tylko przy zmianie wartości.
- **sACN:** multicast i unicast. Wygrywa źródło o najwyższym priorytecie; kilka źródeł o tym samym priorytecie łączone HTP. Pakiety preview, spoza kolejności i ze start code ≠ 0 są pomijane. Timeout źródła konfigurowalny (domyślnie 2,5 s), „stream terminated” usuwa źródło od razu.
- **Brak sygnału DMX:** per warstwa `onSignalLoss`: `Hold` (trzymaj stan) albo `Clear` (`CLEAR` warstwy).

## Indeks mediów (bez ręcznego rescanu)

- Polling `CLS` co 3–5 s, diff z obecnym indeksem, atomowa podmiana.
- `FileSystemWatcher`, gdy folder mediów jest dostępny lokalnie lub przez SMB.
- Trigger na nieistniejący bank/slot → jednorazowy `CLS` i ponowna próba.
- Zmiana indeksu nie rusza aktualnie grających klipów.
- Przycisk "Rescan" w UI jako opcja awaryjna.

## Uruchomienie (wersja deweloperska, bez UI)

```
dotnet run --project src/CasparBridge.Cli                     # most; config: %AppData%\CasparBridge\config.json (tworzony przy pierwszym starcie)
dotnet run --project src/CasparBridge.Cli -- run --config moj.json
dotnet run --project src/CasparBridge.Cli -- send --universe 1 --values 1,2,20    # testowy nadajnik sACN: bank 1, slot 2, play
```

Logi: konsola + `%AppData%\CasparBridge\logs\`.

## Stack

- C# / .NET 8, WPF.
- sACN: własna implementacja E1.31 (parser, merger priorytetów, odbiornik UDP).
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
- [x] Zakresy wartości kanału Transport (patrz mapa kanałów).
