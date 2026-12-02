$ErrorActionPreference='Stop'
$root=$PSScriptRoot
$manifest=Get-Content -LiteralPath (Join-Path $root 'plugin.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$framework=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$csc=Join-Path $framework 'csc.exe'
if(-not (Test-Path $csc)){throw '.NET Framework compiler missing'}
$refs=Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
if(-not (Test-Path (Join-Path $refs 'mscorlib.dll'))){throw '.NET Framework 4.8 targeting pack missing'}
$stage=Join-Path ([IO.Path]::GetTempPath()) ('MyDay-'+[Guid]::NewGuid().ToString('N'))
try {
    [void][IO.Directory]::CreateDirectory((Join-Path $stage 'bin'))
    $exe=Join-Path $stage 'bin\MyDayPlugin.exe'
    $icon=Join-Path $root "Assets\MyDayPlugin.ico"
    & $csc /nologo /noconfig /nostdlib+ /codepage:65001 /target:winexe /platform:anycpu /optimize+ /warnaserror+ "/out:$exe" "/win32icon:$icon" "/resource:$icon,AppShelf.MyDay.Icon.ico" "/reference:$refs\mscorlib.dll" "/reference:$refs\System.dll" "/reference:$refs\System.Core.dll" "/reference:$refs\System.Xml.dll" "/reference:$refs\System.Runtime.Serialization.dll" "/reference:$refs\WindowsBase.dll" "/reference:$refs\PresentationCore.dll" "/reference:$refs\PresentationFramework.dll" "/reference:$refs\System.Xaml.dll" (Join-Path $root 'PluginProtocol.cs') (Join-Path $root 'DayState.cs') (Join-Path $root 'MyDayPlugin.cs') (Join-Path $root 'PluginTheme.cs')
    if($LASTEXITCODE -ne 0){throw 'Compilation failed'}
    if((Get-Item $exe).VersionInfo.FileVersion -ne ($manifest.version+'.0')){throw 'Version mismatch'}
    $assembly=[Reflection.Assembly]::ReflectionOnlyLoad([IO.File]::ReadAllBytes($exe))
    $target=@([Reflection.CustomAttributeData]::GetCustomAttributes($assembly) | Where-Object {$_.AttributeType.FullName -eq 'System.Runtime.Versioning.TargetFrameworkAttribute'})
    if($target.Count -ne 1 -or $target[0].ConstructorArguments[0].Value -ne '.NETFramework,Version=v4.8'){throw 'Wrong target framework'}
    Copy-Item (Join-Path $root 'plugin.json') $stage
    Copy-Item (Join-Path $root 'LICENSE') (Join-Path $stage 'bin')
    Copy-Item (Join-Path $root 'NOTICE.md') (Join-Path $stage 'bin')
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $out=Join-Path $root 'dist'
    [void][IO.Directory]::CreateDirectory($out)
    $package=Join-Path $out ('MyDayPlugin-'+$manifest.version+'.asplugin')
    $temp=$package+'.'+[Guid]::NewGuid().ToString('N')+'.tmp'
    try {
        $archive=[IO.Compression.ZipFile]::Open($temp,[IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach($name in @('plugin.json','bin/MyDayPlugin.exe','bin/LICENSE','bin/NOTICE.md')){
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,(Join-Path $stage $name),$name)
            }
        } finally {$archive.Dispose()}
        $check=[IO.Compression.ZipFile]::OpenRead($temp)
        try {
            $expected=@('plugin.json','bin/MyDayPlugin.exe','bin/LICENSE','bin/NOTICE.md')
            if($check.Entries.Count -ne $expected.Count){throw 'Unexpected package file count'}
            foreach($entry in $check.Entries){
                if($expected -cnotcontains $entry.FullName){throw "Noncanonical package path: $($entry.FullName)"}
                if($entry.Length -le 0){throw "Empty package file: $($entry.FullName)"}
            }
        } finally {$check.Dispose()}
        if([IO.File]::Exists($package)){[IO.File]::Replace($temp,$package,$temp+'.bak');[IO.File]::Delete($temp+'.bak')}
        else{[IO.File]::Move($temp,$package)}
    } finally {if(Test-Path $temp){Remove-Item $temp -Force}}
    Write-Output $package
} finally {Remove-Item -LiteralPath $stage -Recurse -Force}
