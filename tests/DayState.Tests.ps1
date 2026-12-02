$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$refs=Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
$csc=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$exe=Join-Path ([IO.Path]::GetTempPath()) ('MyDayTests-'+[Guid]::NewGuid().ToString('N')+'.exe')
try{
    & $csc /nologo /noconfig /nostdlib+ /warnaserror+ /target:exe "/out:$exe" "/reference:$refs\mscorlib.dll" "/reference:$refs\System.dll" "/reference:$refs\System.Core.dll" "/reference:$refs\System.Xml.dll" "/reference:$refs\System.Runtime.Serialization.dll" (Join-Path $root 'PluginProtocol.cs') (Join-Path $root 'DayState.cs') (Join-Path $PSScriptRoot 'DayState.Tests.cs')
    if($LASTEXITCODE -ne 0){throw 'Test compilation failed'}
    & $exe
    if($LASTEXITCODE -ne 0){throw 'DayState regression failed'}
}finally{if(Test-Path $exe){Remove-Item $exe -Force}}
