param([string]$OutDir="$PSScriptRoot\build",[switch]$Test)
$ErrorActionPreference='Stop'
$net="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
New-Item -ItemType Directory -Force $OutDir | Out-Null
$out=(Resolve-Path $OutDir).Path
Push-Location $PSScriptRoot
try {
  $src=@('/nologo','/platform:x64','/codepage:65001','/r:System.Web.dll','/r:System.Security.dll','/r:System.Net.Http.dll','/r:System.Web.Extensions.dll','/r:System.Xaml.dll',"/r:$net\WPF\WindowsBase.dll","/r:$net\WPF\PresentationCore.dll","/r:$net\WPF\PresentationFramework.dll",'Client.cs','Account.cs','Conversation.cs','Mcp.cs')
  & "$net\csc.exe" /target:winexe "/out:$out\RottiAI.exe" @src
  if($LASTEXITCODE){throw 'Client build failed'}
  Copy-Item LICENSE "$out\RottiAI-LICENSE.txt" -Force
  if($Test){
    & "$net\csc.exe" /main:RottiAI.Tests "/out:$out\RottiAI.Tests.exe" @src Tests.cs
    if($LASTEXITCODE){throw 'Test build failed'}
    & "$out\RottiAI.Tests.exe"
    if($LASTEXITCODE){throw 'Tests failed'}
  }
}finally{Pop-Location}
