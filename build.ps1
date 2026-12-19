param([switch]$Test)
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
    Add-Type -AssemblyName System.Drawing
    $icon=[IO.MemoryStream]::new()
    $writer=[IO.BinaryWriter]::new($icon)
    $sizes=16,24,32,48,64,128,256
    $writer.Write([int16]0)
    $writer.Write([int16]1)
    $writer.Write([int16]$sizes.Length)
    $offset=6+16*$sizes.Length
    $parts=@()
    foreach($size in $sizes){
        $bmp=[Drawing.Bitmap]::new($size,$size)
        $g=[Drawing.Graphics]::FromImage($bmp)
        $g.SmoothingMode='AntiAlias'
        $g.ScaleTransform($size/128.0,$size/128.0)
        $p=[Drawing.Drawing2D.GraphicsPath]::new()
        $p.AddArc(2,2,58,58,180,90)
        $p.AddArc(68,2,58,58,270,90)
        $p.AddArc(68,68,58,58,0,90)
        $p.AddArc(2,68,58,58,90,90)
        $p.CloseFigure()
        $brush=[Drawing.Drawing2D.LinearGradientBrush]::new([Drawing.Point]::new(0,0),[Drawing.Point]::new(104,128),[Drawing.Color]::FromArgb(131,105,251),[Drawing.Color]::FromArgb(59,42,158))
        $g.FillPath($brush,$p)
        $pen=[Drawing.Pen]::new([Drawing.Color]::White,8)
        $pen.StartCap='Round'
        $pen.EndCap='Round'
        $g.DrawArc($pen,24,24,80,80,55,340)
        $g.DrawArc($pen,42,42,44,44,51,348)
        $g.DrawLine($pen,66,66,102,102)
        $data=[IO.MemoryStream]::new()
        $bmp.Save($data,[Drawing.Imaging.ImageFormat]::Png)
        $g.Dispose(); $bmp.Dispose(); $p.Dispose(); $pen.Dispose(); $brush.Dispose()
        $writer.Write([byte]($size%256)); $writer.Write([byte]($size%256))
        $writer.Write([int16]0); $writer.Write([int16]1); $writer.Write([int16]32)
        $writer.Write([int32]$data.Length); $writer.Write([int32]$offset)
        $offset+=$data.Length; $parts+=,$data.ToArray(); $data.Dispose()
    }
    foreach($part in $parts){$writer.Write([byte[]]$part)}
    [IO.File]::WriteAllBytes((Join-Path $PWD 'app.ico'),$icon.ToArray())
    $writer.Dispose()
    $cs="$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    $refs='/nologo','/platform:anycpu','/optimize+','/codepage:65001','/win32icon:app.ico','/r:System.Web.Extensions.dll','/r:System.Runtime.dll','/r:System.Runtime.WindowsRuntime.dll','/r:System.Runtime.InteropServices.WindowsRuntime.dll'
    foreach($winmd in 'Foundation','Devices','Storage'){$refs+="/r:$env:windir\System32\WinMetadata\Windows.$winmd.winmd"}
    $files='Start.cs','Send.cs','Radio.cs','Receiver.cs','Mode.cs'
    if($Test){
        & $cs @refs /target:winexe /define:LOOPTEST /out:LoopTest.exe @files Checks.cs
    } else {
        $contents=$files+@('LICENSE','build.ps1','README.md','verify.py','Checks.cs','docs','Install.cs','pack.ps1','Начни здесь.txt')
        Compress-Archive -LiteralPath $contents -DestinationPath Source.zip -Force
        & $cs @refs /target:winexe /resource:Source.zip,Source.zip /out:QuietDrop.exe @files
    }
    if($LASTEXITCODE){throw 'Compilation failed'}
} finally {Pop-Location}
