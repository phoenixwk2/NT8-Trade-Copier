# Trade Copier

A NinjaTrader 8 add-on that copies trading from one account to others. See the [specification](docs/spec.md) and the
[glossary](GLOSSARY.md). The [change log](CHANGELOG.md) lists every change and how to undo it.

**Status:** version 1.0.0. The acceptance checklist passed on Sim with 0.5.0. Control Center > New > Trade Copier opens it. Add a Copy Group,
choose its Master and Followers, press Save, then turn it ON. **It sends orders.** Since 1.0.0 every account
NinjaTrader knows can be used, live ones included, so check the account names first.

The window opens on the Dashboard: the day's P&L, orders, slippage and copy delay, and each account's position and trading
performance. The day starts at 6:00 PM New York time. Ideas for later are in the [roadmap](ROADMAP.md).

Copy Groups are saved in `Documents\NinjaTrader 8\TradeCopier\settings.xml`. Copying is always off after a restart.

Logs are in `Documents\NinjaTrader 8\TradeCopier\logs`. The window's Logging tab sets how long they are kept and has a debug
switch, which adds detail and shows the log live. Logs contain account names, so do not share or commit them.

> **Never run the Simple Trade Copier V5 indicator and this add-on on the same accounts.** Every trade would be copied
> twice. The add-on refuses to start while V5 has working orders on a group's accounts, but it cannot see a V5 that is
> loaded and idle, and V5 does not check for the add-on at all.

> **In Order Mode, place a target or stop only once the Master is in the position, or use an ATM.** An exit placed while
> the Master is flat is copied as an entry. A Follower that misses the real entry can then end up the wrong way round.

## Build

Create `src/TradeCopier.local.props`, which git ignores, with the folder NinjaTrader is installed in:

```xml
<Project>
  <PropertyGroup>
    <NinjaTraderFolder>C:\Program Files\NinjaTrader 8</NinjaTraderFolder>
  </PropertyGroup>
</Project>
```

The .NET Framework 4.8 targeting pack is needed too. On a PC without it, these extra properties in the same file compile
against the copy of the framework in Windows:

```xml
<AutomaticallyUseReferenceAssemblyPackages>false</AutomaticallyUseReferenceAssemblyPackages>
<FrameworkPathOverride>$(WINDIR)\Microsoft.NET\Framework64\v4.0.30319</FrameworkPathOverride>
<AssemblySearchPaths>{HintPathFromItem};$(FrameworkPathOverride);$(FrameworkPathOverride)\WPF</AssemblySearchPaths>
```

Then build in Visual Studio, or run:

```powershell
dotnet build src/TradeCopier.csproj -c Release
```

The result is `src/bin/Release/TradeCopier.dll`.

So far it has only been built with `dotnet build` (SDK 10.0.405) and the extra properties, not in Visual Studio.

## Test

The automated tests run the real engine against a simulated NinjaTrader, so they need neither NinjaTrader nor an
account. Every test must pass before a merge.

```powershell
dotnet run --project tests/TradeCopier.Tests.csproj -c Release
```

They include the window, except NinjaTrader's own frame around it. To see it without NinjaTrader, this draws its main
states to PNG files:

```powershell
dotnet run --project tests/TradeCopier.Tests.csproj -c Release -- render C:\Temp\copier
```

They cannot prove how NinjaTrader itself behaves. For that, follow the [Sim test checklist](docs/test-checklist.md).

## Install or update

1. Close NinjaTrader.
2. Copy `TradeCopier.dll` into `Documents\NinjaTrader 8\bin\Custom`.
3. Start NinjaTrader. If it asks whether to authorize the add-on, answer yes. Expect this after updates too.

The Log tab then shows `Vendor assembly 'TradeCopier' version='...' loaded.`

## Load test answers

Checked on NinjaTrader 8.1.9.1, 2026-12-27.

| Question | Answer |
|---|---|
| Does NinjaTrader find the DLL in `bin\Custom`, or must it be imported? | It finds it at startup. No import and no change to the NinjaScript references is needed. The menu item then appears under Control Center > New. NinjaTrader asks to authorize a new add-on and saves the answer in `Config.xml` under the class name, `TradeCopierAddOn`, with the DLL's modified time. |
| Which NinjaTrader DLLs must it reference? | `NinjaTrader.Core.dll` (`AddOnBase`) and `NinjaTrader.Gui.dll` (`ControlCenter`, `NTMenuItem`). The build fails without either, and no others are needed for this step. WPF also needs `PresentationCore`, `PresentationFramework` and `WindowsBase` from the .NET Framework, and `System.Xaml` once the add-on has a window of its own. |
| What does updating the DLL require? | NinjaTrader must be closed. While it runs it locks the file, and copying over it fails with "Device or resource busy". Copying the new DLL over the old one and restarting is enough: 0.1.1 replaced 0.1.0 this way. NinjaTrader asked for authorization again after the update, and the saved time changed to the new DLL's. |
