<#
.SYNOPSIS
  MyPlayer 릴리스 빌드: dotnet publish(ffmpeg 제외) → zip, 서명된 msix, 서명 인증서(.cer).

.DESCRIPTION
  GitHub Actions(.github/workflows/release.yml)에서 호출하며 로컬에서도 같은 결과를 만든다.
  FFmpeg DLL(ffmpeg\bin)은 포함하지 않는다(-p:IncludeFFmpeg=false).

  서명 인증서:
   - 환경 변수 MSIX_CERT_BASE64(PFX의 base64)와 MSIX_CERT_PASSWORD가 있으면 그 인증서로 서명한다.
   - 없으면 자체 서명 인증서(CN=MyPlayer)를 만들어 서명하고, 설치 전 신뢰할 수 있도록 .cer를 함께 내보낸다.

.PARAMETER OutDir
  결과물 폴더(기본: 저장소 루트의 artifacts).
#>
param(
    [string]$OutDir = (Join-Path $PSScriptRoot '..\artifacts')
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$csproj = Join-Path $root 'src\MyPlayer.csproj'

New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path
$work = Join-Path $OutDir 'work'
if (Test-Path $work) { Remove-Item -Recurse -Force $work }
New-Item -ItemType Directory -Force $work | Out-Null

# ---- 버전 (csproj의 <Version>) ----
$version = ([xml](Get-Content $csproj -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw "csproj에서 <Version>을 찾지 못했습니다." }
$parts = @($version.Split('.'))
while ($parts.Count -lt 3) { $parts += '0' }
$msixVersion = "$($parts[0]).$($parts[1]).$($parts[2]).0"   # MSIX는 네 자리, 마지막은 0이어야 한다.
Write-Host "버전: $version (MSIX $msixVersion)"

# ---- publish (ffmpeg 제외) ----
$publish = Join-Path $work 'publish'
dotnet publish $csproj -c Release -r win-x64 --self-contained true -p:IncludeFFmpeg=false -o $publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish 실패 ($LASTEXITCODE)" }
if (Test-Path (Join-Path $publish 'ffmpeg')) { throw "publish 결과에 ffmpeg 폴더가 들어 있습니다." }
Get-ChildItem $publish -Filter '*.pdb' | Remove-Item

# ---- zip ----
$zip = Join-Path $OutDir "MyPlayer-$version-win-x64.zip"
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path (Join-Path $publish '*') -DestinationPath $zip
Write-Host "zip: $zip"

# ---- 서명 인증서 ----
$pfx = Join-Path $work 'sign.pfx'
if ($env:MSIX_CERT_BASE64) {
    [IO.File]::WriteAllBytes($pfx, [Convert]::FromBase64String($env:MSIX_CERT_BASE64))
    $password = $env:MSIX_CERT_PASSWORD
    $cert = [Security.Cryptography.X509Certificates.X509Certificate2]::new($pfx, $password)
    Write-Host "서명 인증서: 저장소 시크릿 ($($cert.Subject))"
}
else {
    $password = [Guid]::NewGuid().ToString('N')
    $cert = New-SelfSignedCertificate -Type Custom -Subject 'CN=MyPlayer' -KeyUsage DigitalSignature `
        -FriendlyName 'MyPlayer MSIX' -CertStoreLocation 'Cert:\CurrentUser\My' `
        -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}') -NotAfter (Get-Date).AddYears(3)
    Export-PfxCertificate -Cert $cert -FilePath $pfx -Password (ConvertTo-SecureString $password -AsPlainText -Force) | Out-Null
    Remove-Item "Cert:\CurrentUser\My\$($cert.Thumbprint)"
    Write-Host "서명 인증서: 자체 서명 ($($cert.Subject))"
}
$cer = Join-Path $OutDir "MyPlayer-$version.cer"
[IO.File]::WriteAllBytes($cer, $cert.Export([Security.Cryptography.X509Certificates.X509ContentType]::Cert))

# ---- msix ----
$kits = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\makeappx.exe" -ErrorAction SilentlyContinue |
    Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1
if (-not $kits) { throw "Windows SDK의 makeappx.exe를 찾지 못했습니다." }
$makeappx = $kits.FullName
$signtool = Join-Path $kits.DirectoryName 'signtool.exe'

$layout = Join-Path $work 'msix'
Copy-Item $publish $layout -Recurse
Copy-Item (Join-Path $PSScriptRoot 'msix\Assets') (Join-Path $layout 'Assets') -Recurse
$manifest = Get-Content (Join-Path $PSScriptRoot 'msix\AppxManifest.xml') -Raw -Encoding UTF8
$manifest = $manifest.Replace('__VERSION__', $msixVersion)
$manifest = $manifest.Replace('__PUBLISHER__', [Security.SecurityElement]::Escape($cert.Subject))
[IO.File]::WriteAllText((Join-Path $layout 'AppxManifest.xml'), $manifest, [Text.UTF8Encoding]::new($false))

$msix = Join-Path $OutDir "MyPlayer-$version-win-x64.msix"
& $makeappx pack /o /d $layout /p $msix
if ($LASTEXITCODE -ne 0) { throw "makeappx 실패 ($LASTEXITCODE)" }
& $signtool sign /fd SHA256 /f $pfx /p $password $msix
if ($LASTEXITCODE -ne 0) { throw "signtool 실패 ($LASTEXITCODE)" }
Write-Host "msix: $msix"

Remove-Item -Recurse -Force $work
"version=$version" | Out-File -Append -Encoding utf8 -FilePath ($env:GITHUB_OUTPUT ?? (Join-Path $OutDir 'version.txt'))
