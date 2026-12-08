$ErrorActionPreference = 'Stop'
$dir = 'C:\ProgramData\DJI4G\driver'
$log = Join-Path $dir 'install.log'
try {
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }

    $cert = New-SelfSignedCertificate -Type CodeSigningCert `
        -Subject 'CN=DJI4G Local Driver Signing' `
        -CertStoreLocation 'Cert:\LocalMachine\My' `
        -KeyUsage DigitalSignature -KeyLength 2048 `
        -NotAfter (Get-Date).AddYears(10)

    Export-Certificate -Cert $cert -FilePath (Join-Path $dir 'dji4g.cer') -Force | Out-Null
    Import-Certificate -FilePath (Join-Path $dir 'dji4g.cer') -CertStoreLocation 'Cert:\LocalMachine\Root' | Out-Null
    Import-Certificate -FilePath (Join-Path $dir 'dji4g.cer') -CertStoreLocation 'Cert:\LocalMachine\TrustedPublisher' | Out-Null

    New-FileCatalog -Path $dir -CatalogFilePath (Join-Path $dir 'qcser.cat') -CatalogVersion 2 | Out-Null
    Set-AuthenticodeSignature -FilePath (Join-Path $dir 'qcser.cat') -Certificate $cert | Out-Null

    $out = & pnputil /add-driver (Join-Path $dir 'qcser.inf') /install 2>&1
    $code = $LASTEXITCODE

    ("RESULT=OK`r`nEXIT=$code") | Out-File -FilePath $log -Encoding utf8
    (($out | Out-String).Trim()) | Out-File -FilePath $log -Append -Encoding utf8
} catch {
    ("RESULT=FAIL`r`n" + $_.Exception.Message) | Out-File -FilePath $log -Encoding utf8
}
