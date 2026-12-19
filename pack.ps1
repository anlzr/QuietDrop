$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
    $pkg=New-Item -ItemType Directory -Force -Path 'Release'
    $code=New-Item -ItemType Directory -Force -Path 'Release\Source'
    $setup='Release\QuietDrop-1.2-Setup.exe'
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /codepage:65001 /optimize+ /win32icon:app.ico /resource:QuietDrop.exe,QuietDrop.exe "/out:$setup" Install.cs
    if($LASTEXITCODE){throw 'Installer compilation failed'}
    Copy-Item -LiteralPath 'Начни здесь.txt' -Destination $pkg
    Copy-Item -LiteralPath 'Install.cs','LICENSE','Source.zip','pack.ps1' -Destination $code
    Compress-Archive -LiteralPath $setup,'Release\Начни здесь.txt','Release\Source' -DestinationPath ..\QuietDrop-1.2-Windows-x64.zip -Force
} finally {Pop-Location}
