param([string]$name,[string]$src,[string]$fixture="",[string]$sample="mill_planar")
$ErrorActionPreference="Stop"
try {
if(!$env:NXOPEN_TEST_LOG_DIR){throw "Run this fixture via tools/run_tests.py"}
if($name -notmatch '^[a-zA-Z0-9_-]+$' -or $src -notmatch '^[a-zA-Z0-9_.-]+$' -or $fixture -notmatch '^[a-zA-Z0-9_.-]+$' -or $sample -ne "mill_planar"){throw "Use local fixture names and the mill_planar sample"}
$nx=$env:UGII_BASE_DIR
$env:SP_QA=(New-Item -Path (Join-Path $PSScriptRoot $name) -ItemType Directory).FullName
$env:UGII_TMP_DIR=(New-Item -Path "$env:SP_QA\temp" -ItemType Directory).FullName
$env:UGII_USER_PROFILE_DIR=(New-Item -Path "$env:SP_QA\profile" -ItemType Directory).FullName
Set-Location $env:SP_QA
$m="$nx\NXBIN\managed"
$csc="C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$content=[IO.File]::ReadAllText("$PSScriptRoot\$src")
[IO.File]::WriteAllText("$env:SP_QA\Spiral.cs",$content,[Text.UTF8Encoding]::new($true))
& $csc /nologo /utf8output /target:library /optimize+ /define:SPIRAL_MODULE /r:"$m\NXOpen.dll" /r:"$m\NXOpen.UF.dll" /r:"$m\NXOpenUI.dll" /r:"$m\NXOpen.Utilities.dll" /out:QMSpiral104.dll Spiral.cs
if($LASTEXITCODE -ne 0){throw "Exit DLL compiler $LASTEXITCODE"}
Copy-Item -LiteralPath "$nx\MACH\resource\template_part\metric\$sample.prt" -Destination .\sample.prt
$script=$content
 $env:QM_SPIRAL_POCKET=$null
 $env:QM_SPIRAL_PLANAR=$null
 $body=[Convert]::ToBase64String([IO.File]::ReadAllBytes("$env:SP_QA\QMSpiral104.dll"))
 $sha=(Get-FileHash .\QMSpiral104.dll -Algorithm SHA256).Hash
 $chunks=for($i=0;$i -lt $body.Length;$i+=128){'        "'+$body.Substring($i,[Math]::Min(128,$body.Length-$i))+'"'}
 $script+="`n#if !SPIRAL_MODULE`ninternal static class SPPayload {`n    internal const string Hash=`"$sha`";`n    internal const string Data=`n"+($chunks -join "+`n")+";`n}`n#endif`n"
 $script=$script.Replace("`r`n","`n")
 [IO.File]::WriteAllText("$env:SP_QA\NX_Spiral_Pocket.cs",$script,[Text.UTF8Encoding]::new($false))
if($fixture -like 'ui104*'){
$script=$script.Replace('internal sealed class SPForm {','internal sealed partial class SPForm {').Replace('if(msg==0x110){form=h;Init();return (IntPtr)1;}','if(msg==0x110){form=h;Init();PostMessageW(h,0x8001,Zero,Zero);return (IntPtr)1;} if(msg==0x8001){QA();return (IntPtr)1;}')
}
if ($fixture) {
$script=$script.Replace("public static void Main(string[] args)","private static void InteractiveMain(string[] args)")
$script+=[Environment]::NewLine+(Get-Content -LiteralPath (Join-Path $PSScriptRoot $fixture) -Encoding utf8 -Raw)
}
[IO.File]::WriteAllText("$env:SP_QA\test.cs",$script,[Text.UTF8Encoding]::new($true))
& "$nx\NXBIN\run_journal.exe" "$env:SP_QA\test.cs"
$code=$LASTEXITCODE
if(Test-Path .\window.bmp){Add-Type -AssemblyName System.Drawing; $img=[Drawing.Image]::FromFile("$env:SP_QA\window.bmp"); try{$img.Save("$env:SP_QA\ui.png",[Drawing.Imaging.ImageFormat]::Png)}finally{$img.Dispose()}}
if(Test-Path .\result.txt){$result=Get-Content .\result.txt -Encoding utf8 -Raw; Write-Output $result}
if($code -ne 0 -or $result -notmatch '(?m)^PASS ') { throw "NX exit $code, completion check failed" }
$severe=Get-ChildItem -LiteralPath $env:UGII_TMP_DIR -Filter *.syslog | Select-String -Pattern "Severe error|No RTTI data"
if($severe){Write-Output $severe;throw "Unexpected NX system error"}
} catch {Write-Output $_.Exception.ToString();Write-Output $_.ScriptStackTrace;exit 1}
