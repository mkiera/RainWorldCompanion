$ErrorActionPreference = 'Stop'
Import-Module $env:RWC_UI_MODULE

# The switch beside the Game Hook indicator is on by default and writes what the Game Hook reads.
# A copy the Game Hook starts opens minimized, and a second such copy exits without a message.

$p = Initialize-RwcProfile -Settings @{ theme = 'dark' }
$live = Join-Path $p.AppData 'live'
$autostart = Join-Path $live 'autostart.json'
$note = Join-Path $live 'started-by-game'

function Get-SwitchState {
    $switch = Find-RwcElement -Name 'Start Companion with Rain World' -ControlType CheckBox -TimeoutSeconds 120
    (Get-RwcPattern $switch ([System.Windows.Automation.TogglePattern]::Pattern)).Current.ToggleState
}

Start-Rwc | Out-Null
Assert-Rwc ((Get-SwitchState) -eq 'On') 'the switch starts on'
$written = Get-Content $autostart -Raw | ConvertFrom-Json
Assert-Rwc ($written.Enabled -eq $true) 'the Game Hook is told to start Companion'
Assert-Rwc ($written.ExePath -eq (Resolve-Path $env:RWC_UI_APP).Path) "the Game Hook is given this copy's path ($($written.ExePath))"
Get-RwcTree -Name 'switch-on-tree' | Out-Null
Save-RwcScreenshot -Name 'switch-on' | Out-Null

Find-RwcElement -Name 'Start Companion with Rain World' -ControlType CheckBox | Switch-RwcElement
Start-Sleep -Seconds 2
Assert-Rwc ((Get-SwitchState) -eq 'Off') 'the switch turns off'
Assert-Rwc ((Get-Content $autostart -Raw | ConvertFrom-Json).Enabled -eq $false) 'the Game Hook is told not to start Companion'
Save-RwcScreenshot -Name 'switch-off' | Out-Null

# The indicator still opens Live features.
Find-RwcElement -Name 'Companion Game Hook status' -ControlType Button | Invoke-RwcElement
Find-RwcElement -Name 'Back to saves' -ControlType Button -TimeoutSeconds 10 | Out-Null
Save-RwcScreenshot -Name 'live-features' | Out-Null
Stop-Rwc

$saved = Get-Content (Join-Path $p.AppData 'settings.json') -Raw | ConvertFrom-Json
Assert-Rwc ($saved.startWithGame -eq $false) 'the setting is saved'

# Started by the Game Hook: minimized.
Set-Content -Path $note -Value ([DateTime]::UtcNow.Ticks)
Start-Rwc | Out-Null
$state = (Get-RwcPattern (Get-RwcWindow) ([System.Windows.Automation.WindowPattern]::Pattern)).Current.WindowVisualState
Assert-Rwc ($state -eq 'Minimized') "a copy the Game Hook starts opens minimized ($state)"
Assert-Rwc (-not (Test-Path $note)) 'the note is used once'

# A second copy asked for by the Game Hook exits by itself, with no "already running" box to click.
Set-Content -Path $note -Value ([DateTime]::UtcNow.Ticks)
$second = Start-Process -FilePath $env:RWC_UI_APP -PassThru
Assert-Rwc ($second.WaitForExit(20000)) 'a second copy started by the Game Hook exits by itself'
Assert-Rwc (@(Get-Process RainWorldCompanion -ErrorAction SilentlyContinue).Count -eq 1) 'the first copy is still running'
Stop-Rwc
