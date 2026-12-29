<p align="center">
  <img src="docs/images/banner.svg" alt="Trade Copier for NinjaTrader 8: one account trades, the rest follow" width="100%">
</p>

<p align="center">
  <img alt="Version 1.0.0" src="https://img.shields.io/badge/version-1.0.0-3b9dff">
  <img alt="NinjaTrader 8" src="https://img.shields.io/badge/NinjaTrader-8-45d15a">
  <img alt=".NET Framework 4.8" src="https://img.shields.io/badge/.NET%20Framework-4.8-512bd4">
  <a href="LICENSE"><img alt="License: MIT" src="https://img.shields.io/badge/license-MIT-lightgrey"></a>
</p>

<p align="center">
  <a href="#quick-start">Quick start</a> ·
  <a href="docs/guide.md">User guide</a> ·
  <a href="#before-you-trade">Safety</a> ·
  <a href="docs/development.md">Development</a> ·
  <a href="CHANGELOG.md">Change log</a>
</p>

Trade Copier copies the trading on one NinjaTrader 8 account, the **Master**, to any number of **Follower** accounts. It
runs inside NinjaTrader as an add-on, so it needs no chart and keeps copying when its window is closed.

![The Dashboard with two Copy Groups copying and every Follower in sync](docs/images/dashboard.png)

<sub>All pictures show the real window drawn with demo data against a simulated NinjaTrader. NinjaTrader's own title bar
is not included.</sub>

## Features

- **Two ways of copying.** Execution Mode sends market orders after each Master fill. Order Mode reproduces each Master
  order, including limits, stops, brackets and their changes.
- **Several Copy Groups** at once, each with its own Master, Followers, settings and ON/OFF switch.
- **Sizing and limits.** A quantity multiplier and a maximum position per account.
- **Staying in line.** An Out of Sync flag, a RESET that shows what it will do before it does it, and an optional
  Auto-Correct.
- **A Dashboard** of the day: P&L, orders, slippage, copy delay, positions and trading performance for each account.
- **Logs** of every order, fill, warning and answer, with a debug switch and a live view.

## Before you trade

> [!CAUTION]
> **Trade Copier sends live orders.** Every account NinjaTrader knows can be chosen, real-money, funded and evaluation
> accounts included, and nothing asks twice about a live one. Check the account names before you turn a group on, and try
> your setup on Sim accounts first.

> [!WARNING]
> **Never run the Simple Trade Copier V5 indicator and this add-on on the same accounts.** Every trade would be copied
> twice. The add-on refuses to start while V5 has working orders on a group's accounts, but it cannot see a V5 that is
> loaded and idle.

> [!WARNING]
> **In Order Mode, place a target or stop only once the Master is in the position, or use an ATM.** An exit placed while
> the Master is flat is copied as an entry.

## Quick start

There is no ready-made download. Build the DLL on the PC that runs NinjaTrader.

1. Create `src/TradeCopier.local.props` with your NinjaTrader folder
   ([details](docs/development.md#build)):

   ```xml
   <Project>
     <PropertyGroup>
       <NinjaTraderFolder>C:\Program Files\NinjaTrader 8</NinjaTraderFolder>
     </PropertyGroup>
   </Project>
   ```

2. Build it:

   ```powershell
   dotnet build src/TradeCopier.csproj -c Release
   ```

3. Close NinjaTrader and copy `src/bin/Release/TradeCopier.dll` into `Documents\NinjaTrader 8\bin\Custom`.
4. Start NinjaTrader, authorize the add-on if asked, and open **Control Center > New > Trade Copier**.
5. Add a Copy Group, choose its Master and Followers, press **Save**, then turn it **ON**.

The [user guide](docs/guide.md) covers each step and every setting.

## A look around

| Set up a group | See what RESET will do |
|---|---|
| ![The Copy Groups tab with a group's accounts and settings](docs/images/copy-groups.png) | ![The RESET question listing the order it will send](docs/images/reset.png) |
| **Spot a Follower that fell behind** | **Review the day's trading** |
| ![The Dashboard with one Follower flagged Out of Sync](docs/images/out-of-sync.png) | ![Trading performance for each account](docs/images/performance.png) |

## Documentation

| Document | What it covers |
|---|---|
| [User guide](docs/guide.md) | Installing, setting up, both modes, every setting, RESET, Auto-Correct, troubleshooting |
| [Development](docs/development.md) | Building, testing, screenshots, how NinjaTrader loads the add-on |
| [Specification](docs/spec.md) | What version 1 does, and how it differs from the V5 indicator |
| [Glossary](GLOSSARY.md) | The words used in the window and the code |
| [Sim test checklist](docs/test-checklist.md) | Manual tests in NinjaTrader and their recorded results |
| [Change log](CHANGELOG.md) | Every change in behavior and how to undo it |
| [Roadmap](ROADMAP.md) | Ideas for later |

## Status

Version 1.0.0. The automated tests run the real engine against a simulated NinjaTrader, and the acceptance checklist
passed on Sim accounts in NinjaTrader 8.1.9.1. No trade on a live account is recorded yet, and part-filled orders that are
then changed have only been tested in the simulation ([what to watch](docs/test-checklist.md#watched-in-live-use)).

## Disclaimer

Trading futures and other leveraged products can lose more than you put in. This software is provided as is, without
warranty of any kind. You are responsible for every order it sends, and for whether your broker or evaluation firm allows
trade copying. It is not affiliated with or endorsed by NinjaTrader.

## License

[MIT](LICENSE)
