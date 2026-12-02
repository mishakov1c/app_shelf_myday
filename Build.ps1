$ErrorActionPreference='Stop'
$root=$PSScriptRoot
$manifest=Get-Content -LiteralPath (Join-Path $root 'plugin.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$framework=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$csc=Join-Path $framework 'csc.exe'
if(-not (Test-Path $csc)){throw '.NET Framework compiler missing'}
$stage=Join-Path ([IO.Path]::GetTempPath()) ('MyDay-'+[Guid]::NewGuid().ToString('N'))
try {
    [void][IO.Directory]::CreateDirectory((Join-Path $stage 'bin'))
    $exe=Join-Path $stage 'bin\MyDayPlugin.exe'
    & $csc /nologo /codepage:65001 /target:winexe /platform:anycpu /optimize+ /warnaserror+ "/out:$exe" /reference:System.dll /reference:System.Core.dll /reference:System.Xml.dll /reference:System.Runtime.Serialization.dll "/reference:$framework\WPF\WindowsBase.dll" "/reference:$framework\WPF\PresentationCore.dll" "/reference:$framework\WPF\PresentationFramework.dll" /reference:System.Xaml.dll (Join-Path $root 'PluginProtocol.cs') (Join-Path $root 'DayState.cs') (Join-Path $root 'MyDayPlugin.cs')
    if($LASTEXITCODE -ne 0){throw 'Compilation failed'}
    if((Get-Item $exe).VersionInfo.FileVersion -ne ($manifest.version+'.0')){throw 'Version mismatch'}
    Copy-Item (Join-Path $root 'plugin.json') $stage
    Copy-Item (Join-Path $root 'LICENSE') (Join-Path $stage 'bin')
    Copy-Item (Join-Path $root 'NOTICE.md') (Join-Path $stage 'bin')
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $out=Join-Path $root 'dist'
    [void][IO.Directory]::CreateDirectory($out)
    $package=Join-Path $out ('MyDayPlugin-'+$manifest.version+'.asplugin')
    $temp=$package+'.'+[Guid]::NewGuid().ToString('N')+'.tmp'
    try {
        [IO.Compression.ZipFile]::CreateFromDirectory($stage,$temp)
        if([IO.File]::Exists($package)){[IO.File]::Replace($temp,$package,$temp+'.bak');[IO.File]::Delete($temp+'.bak')}
        else{[IO.File]::Move($temp,$package)}
    } finally {if(Test-Path $temp){Remove-Item $temp -Force}}
    Write-Output $package
} finally {Remove-Item -LiteralPath $stage -Recurse -Force}
