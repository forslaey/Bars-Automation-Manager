param([string] $FilePath = 'C:\Менеджер автоматизации Барс\_barsmanager\winac.exe')

$ErrorActionPreference = 'Stop'
if (-not (Get-PSDrive -Name Cert -ErrorAction SilentlyContinue)) {
    Import-Module (Join-Path $PSHOME 'Modules\Microsoft.PowerShell.Security\Microsoft.PowerShell.Security.psd1')
}
& (Join-Path $PSScriptRoot 'Sign-File.ps1') -FilePath $FilePath -CertificateThumbprint '0B1C0B1DA59C6E46CD8A811EFFA4E6A925796785'
