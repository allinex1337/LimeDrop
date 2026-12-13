$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
Add-Type -AssemblyName System.Drawing
$bitmap=[Drawing.Bitmap]::new(64,64)
$graphics=[Drawing.Graphics]::FromImage($bitmap)
$graphics.SmoothingMode='AntiAlias'
$lime=[Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#BCDC4D'))
$graphics.FillEllipse($lime,1,1,62,62)
$pen=[Drawing.Pen]::new([Drawing.Color]::FromArgb(20,25,16),5)
$graphics.DrawLine($pen,32,12,32,38)
$graphics.DrawLines($pen,[Drawing.Point[]]@([Drawing.Point]::new(19,26),[Drawing.Point]::new(32,39),[Drawing.Point]::new(45,26)))
$graphics.DrawLine($pen,16,48,48,48)
$file=[IO.File]::Create("$PSScriptRoot\logo.ico")
[Drawing.Icon]::FromHandle($bitmap.GetHicon()).Save($file)
$file.Dispose()
$framework="C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
& "$framework\csc.exe" /nologo /target:winexe /platform:x64 /codepage:65001 /optimize /win32icon:logo.ico /out:LimeDrop.exe /resource:main.xaml,main.xaml /r:System.Xaml.dll /r:System.Windows.Forms.dll /r:"$framework\WPF\PresentationFramework.dll" /r:"$framework\WPF\PresentationCore.dll" /r:"$framework\WPF\WindowsBase.dll" /r:System.Web.Extensions.dll /r:System.Net.Http.dll App.cs Media.cs Queue.cs
exit $LASTEXITCODE
