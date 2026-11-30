param([string]$Pacote)
$ErrorActionPreference = 'Stop'
$raiz = Split-Path -Parent $PSScriptRoot
$cache = Join-Path $PSScriptRoot '.compilacao'
$nativo = Join-Path $cache 'sdk'
New-Item -ItemType Directory -Force -Path $nativo | Out-Null
$versao = '1.0.3719.77'
$hash = '2f6be3a10a1a8d6d1fde986af4131dab344f8181fffe75590824e0f4b037ed73'
if (-not $Pacote) {
    $Pacote = Join-Path $cache "Microsoft.Web.WebView2.$versao.nupkg"
    if (-not (Test-Path -LiteralPath $Pacote)) {
        $endereco = "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$versao/microsoft.web.webview2.$versao.nupkg"
        Invoke-WebRequest -UseBasicParsing -Uri $endereco -OutFile $Pacote
    }
}
if ((Get-FileHash -Algorithm SHA256 -LiteralPath $Pacote).Hash.ToLowerInvariant() -ne $hash) {
    throw 'Pacote WebView2 diferente da versao oficial esperada.'
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Pacote).Path)
try {
    $arquivos = @{
        'lib/net462/Microsoft.Web.WebView2.Core.dll' = 'Microsoft.Web.WebView2.Core.dll'
        'lib/net462/Microsoft.Web.WebView2.WinForms.dll' = 'Microsoft.Web.WebView2.WinForms.dll'
        'runtimes/win-x64/native/WebView2Loader.dll' = 'WebView2Loader.dll'
        'LICENSE.txt' = 'Licenca.txt'
    }
    foreach ($item in $arquivos.GetEnumerator()) {
        $entrada = $zip.GetEntry($item.Key)
        if (-not $entrada) { throw ('Recurso ausente: ' + $item.Key) }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entrada, (Join-Path $nativo $item.Value), $true)
    }
}
finally { $zip.Dispose() }

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$saida = Join-Path $cache 'Passagens_LATAM.exe'
$argumentos = @('/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/codepage:65001',
    "/out:$saida", '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll',
    '/r:System.Web.dll', '/r:System.Web.Extensions.dll', '/r:System.Windows.Forms.dll')
foreach ($referencia in @('Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll')) {
    $argumentos += '/r:' + (Join-Path $nativo $referencia)
}
foreach ($recurso in $arquivos.Values) {
    $argumentos += '/resource:' + (Join-Path $nativo $recurso) + ',SDK.' + $recurso
}
$argumentos += '/resource:' + (Join-Path $raiz 'Extensao\latam.js') + ',Passagens.latam.js'
$argumentos += '/resource:' + (Join-Path $PSScriptRoot 'Aeroportos.tsv') + ',Passagens.Aeroportos.tsv'
$argumentos += @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File | ForEach-Object { $_.FullName })
& $csc @argumentos
if ($LASTEXITCODE -ne 0) { throw 'A compilacao falhou.' }
$versaoApp = ([Diagnostics.FileVersionInfo]::GetVersionInfo($saida).FileVersion -replace '\.0$','')
$executavel = Join-Path $raiz "Passagens_LATAM_Flexivel_${versaoApp}.exe"
Copy-Item -LiteralPath $saida -Destination $executavel -Force
Copy-Item -LiteralPath (Join-Path $nativo 'Licenca.txt') -Destination (Join-Path $raiz 'Licenca-WebView2.txt') -Force
Write-Output $executavel
