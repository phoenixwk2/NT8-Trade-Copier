# Development

How to build and test Trade Copier. Installing it is in the [user guide](guide.md#install-update-remove).

## Build

You need Windows, NinjaTrader 8 and a .NET SDK. Create `src/TradeCopier.local.props`, which git ignores, with the folder
NinjaTrader is installed in:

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

Then run:

```powershell
dotnet build src/TradeCopier.csproj -c Release
```

The result is `src/bin/Release/TradeCopier.dll`. It has only been built this way (SDK 10.0.405, with the extra
properties), not in Visual Studio.

## Release

`scripts/package.ps1` builds the zip that NinjaTrader imports, from a tag, branch or commit in a temporary checkout:

```powershell
.\scripts\package.ps1 -Ref v1.0.0
```

It writes `dist/TradeCopier-<version>.zip`, holding `TradeCopier.dll` and an `Info.xml` with the NinjaTrader version the
DLL was built against. Import it on a PC with NinjaTrader before attaching it to a GitHub release. CI cannot build it.

## Test

The automated tests run the real engine against a simulated NinjaTrader, so they need neither NinjaTrader nor an
account. Every test must pass before a merge: GitHub runs them on each pull request (`.github/workflows/ci.yml`) and
refuses the merge if they fail. The add-on itself is not built there, because that needs NinjaTrader's DLLs, so build it
locally after changing `TradeCopierAddOn.cs` or `CopierWindow.cs`, which the tests leave out.

```powershell
dotnet run --project tests/TradeCopier.Tests.csproj -c Release
```

They include the window, except NinjaTrader's own frame around it. They cannot prove how NinjaTrader itself behaves. For
that, follow the [Sim test checklist](test-checklist.md).

## Changes to main

`main` takes no direct pushes. Work on a branch, push it, open a pull request and merge it on GitHub, then update the
local copy with `git pull`. `scripts/protect-github.ps1` sets up these rules, and also keeps `main` and the version tags
from being deleted or rewritten.

## Pictures

To see the window without NinjaTrader, this draws its main states, error cases included, to PNG files:

```powershell
dotnet run --project tests/TradeCopier.Tests.csproj -c Release -- render C:\Temp\copier
```

The documentation's screenshots are drawn from demo data by `tests/DocScreenshots.cs`. Draw them again after any change
to the window:

```powershell
dotnet run --project tests/TradeCopier.Tests.csproj -c Release -- screenshots docs/images
```

The banner, `docs/images/banner.svg`, is edited by hand. Git ignores images everywhere except `docs/images`.

## Layout

| Folder | Holds |
|---|---|
| `src/Engine` | Copying. It knows nothing about the window |
| `src/Groups` | Copy Groups, saved settings, accounts and the Dashboard's figures |
| `src/Window` | The window |
| `src` | The add-on itself and the file log |
| `tests` | The simulated NinjaTrader and the tests |

Why the add-on and not the window owns copying is in [ADR 0001](adr/0001-add-on-owns-copying-window-is-a-view.md).

## How NinjaTrader loads the add-on

Checked on NinjaTrader 8.1.9.1, 2026-12-27.

| Question | Answer |
|---|---|
| Does NinjaTrader find the DLL in `bin\Custom`, or must it be imported? | It finds it at startup. No import and no change to the NinjaScript references is needed. The menu item then appears under Control Center > New. NinjaTrader asks to authorize a new add-on and saves the answer in `Config.xml` under the class name, `TradeCopierAddOn`, with the DLL's modified time. |
| Which NinjaTrader DLLs must it reference? | `NinjaTrader.Core.dll` (`AddOnBase`) and `NinjaTrader.Gui.dll` (`ControlCenter`, `NTMenuItem`). The build fails without either, and no others are needed for this step. WPF also needs `PresentationCore`, `PresentationFramework` and `WindowsBase` from the .NET Framework, and `System.Xaml` once the add-on has a window of its own. |
| What does updating the DLL require? | NinjaTrader must be closed. While it runs it locks the file, and copying over it fails with "Device or resource busy". Copying the new DLL over the old one and restarting is enough: 0.1.1 replaced 0.1.0 this way. NinjaTrader asked for authorization again after the update, and the saved time changed to the new DLL's. |
| What does the import zip need? | The DLL and `Info.xml` in the root of the zip. No `AdditionalReferences.txt`: NinjaTrader adds the reference to `bin\Custom\NinjaTrader.Custom.csproj` itself. Checked 2026-12-29. |
| What happens on import? | It warns that the add-on runs automatically, and when `TradeCopier.dll` is already there it asks to replace it. Importing works while NinjaTrader runs, even with the DLL loaded, and takes effect after a restart. This also replaced a DLL that had been copied by hand. |
| What does **Remove NinjaScript Assembly** do? | It deletes the DLL at once and asks for a restart. Groups and logs stay. |
