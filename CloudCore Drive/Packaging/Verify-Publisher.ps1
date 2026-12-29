[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AppDirectory,
    [Parameter(Mandatory)][string]$Msi,
    [Parameter(Mandatory)][string]$Setup
)
$ErrorActionPreference = 'Stop'
$publisher = 'CloudCoreSoft'
$app = (Resolve-Path -LiteralPath (Join-Path $AppDirectory 'CloudCoreDrive.exe')).Path
foreach ($file in @($app, (Resolve-Path -LiteralPath $Setup).Path)) {
    if ([Diagnostics.FileVersionInfo]::GetVersionInfo($file).CompanyName -cne $publisher) {
        throw "$file does not identify $publisher as CompanyName."
    }
}

$installer = New-Object -ComObject WindowsInstaller.Installer
$database = $installer.OpenDatabase((Resolve-Path -LiteralPath $Msi).Path, 0)
$view = $database.OpenView('SELECT `Value` FROM `Property` WHERE `Property` = ''Manufacturer''')
$view.Execute()
$record = $view.Fetch()
if ($null -eq $record -or $record.StringData(1) -cne $publisher) {
    throw "The MSI does not identify $publisher as Manufacturer."
}

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$process = Start-Process -FilePath $app -ArgumentList '--about' -PassThru
try {
    $window = $null
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    while (!$window -and !$process.HasExited -and [DateTime]::UtcNow -lt $deadline) {
        $handle = $process.MainWindowHandle
        if ($handle -ne [IntPtr]::Zero) {
            $window = [Windows.Automation.AutomationElement]::FromHandle($handle)
        }
        else {
            Start-Sleep -Milliseconds 200
            $process.Refresh()
        }
    }
    if ($null -eq $window) { throw 'The About window did not open.' }

    foreach ($label in @("Publisher: $publisher", 'https://cloudcoresoft.com/')) {
        $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $label)
        $element = $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
        if ($null -eq $element -or $element.Current.IsOffscreen -or $element.Current.BoundingRectangle.IsEmpty) {
            throw "About does not visibly show $label."
        }
    }

    Write-Host "Verified About, application EXE, MSI manufacturer and setup EXE publisher ($publisher)."
}
finally {
    if (!$process.HasExited) {
        $null = $process.CloseMainWindow()
        if (!$process.WaitForExit(3000)) { $process.Kill() }
    }
    $process.Dispose()
}
