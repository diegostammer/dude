$ErrorActionPreference = 'Stop'
$toolsDir = Split-Path -Parent $MyInvocation.MyCommand.Definition
Install-ChocolateyZipPackage -PackageName 'dude' -UnzipLocation $toolsDir `
  -Url 'https://github.com/diegostammer/dude/releases/download/v@VERSION@/dude-@VERSION@-win-x86.zip' `
  -Checksum '@SHA256_win-x86@' -ChecksumType 'sha256' `
  -Url64bit 'https://github.com/diegostammer/dude/releases/download/v@VERSION@/dude-@VERSION@-win-x64.zip' `
  -Checksum64 '@SHA256_win-x64@' -ChecksumType64 'sha256'
Install-ChocolateyShortcut -ShortcutFilePath "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\DUDE.lnk" -TargetPath "$toolsDir\dude.exe"
