<#
    NFC Reader - USB driver helper
    -------------------------------
    Installs the USB-serial driver that your reader needs, using the official
    WCH installer that ships with the tool package:

        drivers\CH341SER.EXE   WCH CH340/CH341 USB-to-serial driver (DigiCert signed)

    IMPORTANT
      * This script NEVER installs anything without asking you first.
      * It only offers the installer that matches the hardware actually present.
      * The PCR532 reader (USB\VID_2341&PID_0043) already uses the Microsoft
        built-in CDC driver (usbser.sys) and needs NO extra driver. Installing
        the libusb CDC driver over it can break the working COM port, so the
        script will refuse to do that.
      * The libusb-win32 CDC installer (Cdc_com.exe) that was part of the
        original package has been REMOVED from this project. It was a 2010
        self-extracting installer signed with a WoSign certificate, it is
        flagged by 6/70 VirusTotal engines (all generic heuristics such as
        "Riskware/DrvSky" and "Artemis!<md5>"), and it installs a kernel
        driver via dpinst. It is not needed: Windows already contains the CDC
        ACM driver that this reader needs. See MALWARE_REPORT.md, section 5.

    Usage (run in an elevated PowerShell, or let the script elevate itself):

        powershell -ExecutionPolicy Bypass -File .\install_drivers.ps1
#>

[CmdletBinding()]
param(
    [switch]$NoElevation
)

$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Definition
$driverDir = Join-Path $scriptDir 'drivers'

function Write-Info($msg) { Write-Host "[i] $msg" -ForegroundColor Cyan }
function Write-Ok($msg)   { Write-Host "[+] $msg" -ForegroundColor Green }
function Write-Warn($msg) { Write-Host "[!] $msg" -ForegroundColor Yellow }
function Write-Err($msg)  { Write-Host "[x] $msg" -ForegroundColor Red }

# ---------------------------------------------------------------- elevation
function Test-Admin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    return (New-Object Security.Principal.WindowsPrincipal $id).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not (Test-Admin) -and -not $NoElevation) {
    Write-Warn "Administrator rights are required to install a driver."
    Write-Info "Re-launching elevated..."
    $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$($MyInvocation.MyCommand.Path)`"")
    try {
        Start-Process -FilePath (Get-Process -Id $PID).Path -Verb RunAs -ArgumentList $argList -Wait
    } catch {
        Write-Err "Elevation was declined or failed: $($_.Exception.Message)"
    }
    exit
}

# ---------------------------------------------------------------- inventory
Write-Host ''
Write-Host '  NFC Reader - USB driver helper' -ForegroundColor White
Write-Host '  -------------------------------' -ForegroundColor White
Write-Host ''

$ports = Get-CimInstance Win32_PnPEntity | Where-Object { $_.PNPClass -eq 'Ports' }

Write-Info 'Serial ports currently present:'
foreach ($p in $ports) {
    Write-Host ("    {0,-28} {1}" -f $p.Name, $p.DeviceID)
}
if (-not $ports) { Write-Host '    (none)' }

Write-Host ''
Write-Info 'Relevant USB devices:'
$usb = Get-PnpDevice -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -like 'USB\*' }
foreach ($d in $usb) {
    if ($d.InstanceId -match 'VID_1A86|VID_2341|VID_0403|VID_10C4|VID_1BEE') {
        Write-Host ("    {0,-30} {1,-12} {2}" -f $d.FriendlyName, $d.Status, $d.InstanceId)
    }
}

# ---------------------------------------------------------------- decision
$ch34x = $usb | Where-Object { $_.InstanceId -match 'VID_1A86&PID_(5523|7523|5722|5512)' }
$pcrc  = $usb | Where-Object { $_.InstanceId -match 'VID_2341&PID_0043' }

Write-Host ''

if ($pcrc) {
    Write-Ok 'PCR532 reader found (USB\VID_2341&PID_0043).'
    $cdc = $pcrc | Where-Object { $_.InstanceId -match 'MI_01' }
    if ($cdc -and $cdc.Status -eq 'OK') {
        Write-Ok  'Its serial interface already has a working driver (Microsoft CDC ACM / usbser.sys).'
        Write-Info 'No driver installation is required - just plug the reader in and pick the COM port.'
    } else {
        Write-Warn 'The serial interface is missing a driver.'
        Write-Info 'Reboot / replug the reader first. Windows usually binds usbser.sys automatically.'
    }
}

if ($ch34x) {
    $missing = $ch34x | Where-Object { $_.Status -ne 'OK' -or $_.Problem -ne 0 }
    if ($missing) {
        Write-Warn 'CH340/CH341 device found without a working driver.'
        $inst = Join-Path $driverDir 'CH341SER.EXE'
        if (Test-Path $inst) {
            Write-Info "Installer available: $inst"
            Write-Host ''
            Write-Host '  CH341SER.EXE is the official WCH driver (SHA256' ' 391A6152...2884B8,'
            Write-Host '  DigiCert signed). On Windows 10/11 it may be blocked because the'
            Write-Host '  bundled version is signed by an older certificate - in that case'
            Write-Host '  download the current signed driver from https://www.wch.cn/downloads/CH341SER_EXE.html'
            Write-Host ''
            $ans = Read-Host 'Install CH341SER.EXE now? [y/N]'
            if ($ans -eq 'y' -or $ans -eq 'Y') {
                Write-Info 'Running CH341SER.EXE ...'
                $p = Start-Process -FilePath $inst -Wait -PassThru
                Write-Ok "Installer finished (exit code $($p.ExitCode)). Replug the reader."
            } else {
                Write-Info 'Skipped.'
            }
        } else {
            Write-Err "Installer not found at $inst"
        }
    } else {
        Write-Ok 'CH340/CH341 device already has a working driver.'
    }
}

if (-not $pcrc -and -not $ch34x) {
    Write-Warn 'No supported reader detected on USB.'
    Write-Info 'Supported hardware:'
    Write-Info '  * PCR532 / PN532 clones with an on-board CDC chip  (VID_2341&PID_0043)'
    Write-Info '  * CH340/CH341 based PN532 clones                       (VID_1A86&PID_*)'
}

Write-Host ''
Write-Ok 'Done.'
Write-Host ''
exit 0
