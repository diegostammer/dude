# Building DUDE from source

DUDE is free software (GPL-3.0-or-later). Every release also publishes a source tarball
(`dude-<version>-src.tar.gz`, made with `git archive`), which builds the same way as a clone.

## Requirements

- .NET SDK 10 (see `global.json`); nothing else for a plain build.
- Linux, to run the app: the X11 libraries `libx11-6 libice6 libsm6 libfontconfig1` and ICU.
- Packaging only: Python 3; `scripts/tools.sh` downloads nfpm and appimagetool into `.tools/`.

## Build, test and run

```sh
dotnet build Dude.slnx
scripts/coverage.sh                 # all tests, coverage report and the 100% gate for the core libraries
dotnet run --project src/Dude.Desktop
dotnet run --project src/Dude.Desktop -- --screenshot shot.png   # render the window to a PNG and exit
```

### PowerShell editor tests

The PowerShell editor's tests run a real PowerShell 7 and PowerShell Editor Services (PSES). `scripts/fetch-powershell.sh`
downloads PSES (and, on Linux x64 without `pwsh` on the PATH, PowerShell 7) into `.tools/` of the main checkout, where
every worktree finds them; `scripts/ci-local.sh` and the CI workflow run it before the tests. Two environment variables
point the tests elsewhere:

| Variable | What | Default |
|---|---|---|
| `DUDE_PWSH` | the `pwsh` executable | `pwsh` on the PATH, else `.tools/powershell/pwsh` |
| `DUDE_PSES` | the unzipped PSES release (holds `PowerShellEditorServices/Start-EditorServices.ps1`) | `.tools/pses` |

### Live tests on Windows

Some SQL Server features exist only on Windows (Integration Services and its catalog, Analysis Services job steps,
WMI alerts, the data collector, Machine Learning Services with Python, policy jobs) or need a Windows client (the
registry's client aliases, WMI service state, administrative shares, shared memory). Their live tests run only when
`DUDE_TEST_MSSQL_WINDOWS` holds a connection string to SQL Server on Windows, and skip otherwise:

| Class | Where it runs |
|---|---|
| `Dude.Tools.Tests.MicrosoftLiveTests` (WMI alert, SSIS/SSAS job steps, data collector) | any client, SQL login |
| `Dude.Tools.Tests.MicrosoftLiveTests` (SSIS catalog) | Windows authentication: the catalog refuses SQL logins |
| `Dude.App.Tests.WindowsLiveTests` (policy health, Python, PREDICT) | any client |
| `Dude.App.Tests.WindowsLiveTests` (registry aliases, WMI, administrative share) | a Windows computer |
| `Dude.App.Tests.SqlServerWindowsUiTests` | anywhere (a Linux container); on Windows with `DUDE_TEST_MSSQL_SERVER` |
| `Dude.Drivers.SqlServer.Tests.WindowsServerTests` (shared memory) | the Windows computer of the server |
| `Dude.App.Tests.WindowsAgentUiTests` (Agent properties the server writes to the registry) | any client |
| `Dude.App.Tests.WindowsFullTextUiTests` (full-text indexes, populations, their Agent schedules) | any client |
| `Dude.App.Tests.WindowsMultiserverUiTests` (master and target servers, multiserver jobs and plans) | any client, with `DUDE_TEST_MSSQL_WINDOWS_TARGET` |
| `Dude.App.Tests.WindowsEncryptionUiTests` (Always Encrypted in place: the server's answer without an enclave) | any client |

`scripts/windows-live.sh` runs them all against a VirtualBox VM with SQL Server 2022 on Windows Server, from WSL:

```sh
DUDE_WINDOWS_ENV=~/private/mssql-windows.env scripts/windows-live.sh   # --wsl-only or --vm-only for one half
```

The env file (never in the repository) sets `SA_PASSWORD`, `VM_NAME` and `VM_PASSWORD`, the password of the VM's administrator (and optionally `VM_ADMIN`, default Administrator,
`WINDOWS_PORT`, default 14333, `WINDOWS_TARGET_PORT`, default 14335, and `WINDOWS_HOST`, default the WSL gateway). The script runs the server-side classes
from WSL over TCP to the host port forwarded to the VM's 1433, then copies the built test folders into the VM through
VirtualBox guest control and runs the Windows-client classes there (installing the .NET 10 SDK in the VM on first
use). It skips with a message when the env file, the server or the VM is missing. Logs, passwords masked, go to
`artifacts/windows-live/`.

The WSL half writes its test results to `artifacts/windows-live/trx/` (emptied at the start of each run). The feature
gate of `scripts/ci-local.sh` reads that folder besides `coverage/trx`, so the features whose only tests need SQL
Server on Windows (full-text population on Windows, multiserver administration, the Agent's registry-backed
properties) count once `scripts/windows-live.sh` has passed: run it before `scripts/ci-local.sh` when they changed. A
test skipped in one run (the Windows tests in the Linux run) does not cancel its pass in the other.

The multiserver tests need a second, **named** instance on the VM (`TARGET`, Developer edition from Microsoft's
SQL Server 2022 setup, TCP on static port 1435 with a firewall rule, mixed authentication with the same sa password,
its Agent running as `NT Service\SQLAgent$TARGET` with `MsxEncryptChannelOptions` = 1 under
`HKLM\SOFTWARE\Microsoft\Microsoft SQL Server\MSSQL16.TARGET\SQLServerAgent`, as Microsoft documents for a target
without a trusted certificate) and the VirtualBox NAT rule host 14335 → guest 1435. SQL Server on Linux has no
multiserver administration (its Agent's `sp_msx_enlist` times out), so these tests have no Linux counterpart.

The VM needs, besides the engine and Agent: Integration Services with the SSISDB catalog (CLR enabled, the catalog
made through the `Microsoft.SqlServer.Management.IntegrationServices` API); Machine Learning Services with Python 3.10
and Microsoft's `revoscalepy` set up as Microsoft documents for SQL Server 2022 (`RegisterRext.exe /configure`,
`external scripts enabled`, a restart); its `BUILTIN\Administrators` group as sysadmin; and a current cumulative
update (on 2022 RTM the data collector's T-SQL collection sets fail in their Generate T-SQL Package task with "The
given key was not present in the dictionary", fixed in CU4).

## Packages

```sh
packaging/build.sh linux-x64        # .tar.gz, .deb, .rpm, Arch .pkg.tar.zst, AppImage
packaging/build.sh linux-arm64
packaging/build.sh win-x64          # .zip and -portable.zip (win-x86, win-arm64 too)
packaging/build.sh osx-arm64        # DUDE.app in a .zip, and a .dmg when run on macOS (osx-x64 too)
packaging/build.sh linux-x64 --channel preview   # installs side by side with the stable channel
```

The Windows installer (Velopack), the Flatpak and the Arch package check are built in CI
(`.github/workflows/ci.yml`). `scripts/release-manifests.py <version>` fills the winget, Scoop,
Chocolatey, Homebrew and AUR manifests with the release checksums.

## Local CI

`scripts/ci-local.sh` runs everything that can run on a Linux machine: format check, build with
analysers, all tests with the coverage gate, the feature traceability gate, Linux packaging and
package checks, and a real launch that saves a screenshot.
