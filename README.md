# ИЗВОД (Izvod.exe)

Аутоматско преузимање банковних извода (NLB, Raiffeisen) из Gmail-а и штампа **искључиво** на HP LaserJet 1010.

- Упутство за инсталацију и коришћење: [`docs/UPUTSTVO.md`](docs/UPUTSTVO.md)
- Извештај о тестирању и ограничења: [`docs/IZVESTAJ-TESTIRANJA.md`](docs/IZVESTAJ-TESTIRANJA.md)
- Изграђен `Izvod.exe`: картица **Releases** (свака измена кода се аутоматски гради и тестира на Windows-у)

## Архитектура

Једна самостална .NET 8 WinForms апликација + локална SQLite база. Без сервера и плаћених сервиса.

```
Gmail API (само читање, OAuth 2.0 + PKCE)
      │  поруке од ebankizvod@nlb.rs / RaiffeisenOnline@raiffeisenbank.rs (и прочитане)
      ▼
Processor ── провера DKIM/DMARC/SPF (Gmail Authentication-Results)
      │      провера PDF-а, SHA-256, банка/рачун/број извода
      │      евиденција (SQLite, synchronous=FULL) – стања: Чека → Шаље се → У реду → Предато / За проверу
      ▼
WindowsPrinterBackend ── PDF → слика 600 dpi (Windows.Data.Pdf, локално) → ИСКЉУЧИВО именовани штампач
      │                  праћење посла у Windows реду (WMI) по јединственом називу IZVOD-000123-1
      ▼
HP LaserJet 1010
```

| Пројекат | Садржај |
|---|---|
| `src/Izvod.Core` | правила банака, провера аутентичности, спречавање двоструке штампе, опоравак после прекида |
| `src/Izvod.Data` | SQLite евиденција |
| `src/Izvod.Windows` | Gmail клијент, штампа, DPAPI шифровање, аутоматско покретање |
| `src/Izvod` | кориснички интерфејс (ћирилица), иконица поред сата |
| `tests/Izvod.Tests` | тестови логике (раде и без Windows-а) |
| `tests/Izvod.WinTests` | интеграциони тестови на стварном Windows реду за штампу |

Изградња: `dotnet publish src/Izvod/Izvod.csproj -c Release -o publish` (Windows, .NET 8 SDK).

**У репозиторијум се никада не уписују изводи, базе ни приступни подаци** (`.gitignore` + провера у CI).

© Slavia Brothers, Geneva
