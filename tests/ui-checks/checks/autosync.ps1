$ErrorActionPreference = 'Stop'
Import-Module $env:RWC_UI_MODULE

# Turning Autosync on asks which file to keep when the two differ, copies that one over the other
# with a backup first, and from then on refuses a copy that would drop a campaign.

# Dark, so the dialog is checked in both themes: the last step switches to light.
$p = Initialize-RwcProfile -Settings @{ theme = 'dark' }
$fixtures = Join-Path $PSScriptRoot '..\..\RainWorldCompanion.Core.Tests\Fixtures'
$local = Join-Path $p.Saves 'sav'
$online = Join-Path $p.Saves 'online_sav'
$local2 = Join-Path $p.Saves 'sav2'
$online2 = Join-Path $p.Saves 'online_sav2'

# Slot 2: the local file holds no campaign and is the newer one. The online file holds the campaigns.
Copy-Item (Join-Path $fixtures 'online_sav.bin') $local2 -Force
Copy-Item (Join-Path $fixtures 'sav2.bin') $online2 -Force
(Get-Item $online2).LastWriteTimeUtc = (Get-Date).ToUniversalTime().AddHours(-2)

function Get-Hash($Path) { (Get-FileHash $Path -Algorithm SHA256).Hash }

$localHash = Get-Hash $local
$oldOnlineHash = Get-Hash $online
$emptyLocal2Hash = Get-Hash $local2
$online2Hash = Get-Hash $online2
Assert-Rwc ($localHash -ne $oldOnlineHash) 'sav and online_sav differ before autosync'
Assert-Rwc ($emptyLocal2Hash -ne $online2Hash) 'sav2 and online_sav2 differ before autosync'

Start-Rwc | Out-Null

function Show-Element($Element) {
    $obj = $null
    if ($Element.TryGetCurrentPattern([System.Windows.Automation.ScrollItemPattern]::Pattern, [ref]$obj)) {
        $obj.ScrollIntoView()
        Start-Sleep -Milliseconds 500
    }
}

function Wait-Hash($Path, $Hash, $What) {
    $deadline = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $deadline) {
        # The app replaces the file while this polls, so a read can find it missing or locked.
        try { if ((Get-Hash $Path) -eq $Hash) { return } } catch { }
        Start-Sleep -Milliseconds 500
    }
    throw "timed out waiting for $What"
}

function Get-Switch($Slot) { Find-RwcElement -Name "Autosync SLOT $Slot" -ControlType CheckBox -TimeoutSeconds 20 }

function Get-SwitchState($Slot) {
    (Get-RwcPattern (Get-Switch $Slot) ([System.Windows.Automation.TogglePattern]::Pattern)).Current.ToggleState
}

function Open-StartDialog($Slot) {
    # Right after launch the window can still rebuild the slot list, and a toggle sent then is lost.
    for ($try = 1; $try -le 3; $try++) {
        $switch = Get-Switch $Slot
        Show-Element $switch
        Switch-RwcElement $switch
        try { return Find-RwcWindow -Title 'Turn on Autosync' -TimeoutSeconds 10 }
        catch { if ((Get-SwitchState $Slot) -ne 'Off' -or $try -eq 3) { throw } }
        Write-Host "retrying the slot $Slot switch"
    }
}

function Test-Selected($Dialog, $Name) {
    $radio = Find-RwcElement -Name $Name -ControlType RadioButton -Scope $Dialog
    (Get-RwcPattern $radio ([System.Windows.Automation.SelectionItemPattern]::Pattern)).Current.IsSelected
}

$switch = Get-Switch 2
Show-Element $switch
Save-RwcScreenshot -Name 'autosync-off' | Out-Null

# Slot 2, cancelled: nothing is written and the switch goes back to off.
$dialog = Open-StartDialog 2
Get-RwcTree -Scope $dialog -Name 'start-dialog-slot2-tree' | Out-Null
$texts = Get-RwcText $dialog
Save-RwcScreenshot -Name 'autosync-start-slot2' -Window 'Turn on Autosync' | Out-Null
Assert-Rwc (Test-Selected $dialog 'Online play  (online_sav2)') 'the file that holds the campaigns is the one suggested'
Assert-Rwc (@($texts | Where-Object { $_ -eq 'online_sav2 replaces sav2.' }).Count -eq 1) 'the dialog says which file replaces which'
Find-RwcElement -Name 'Cancel' -ControlType Button -Scope $dialog | Invoke-RwcElement
Start-Sleep -Seconds 2
Assert-Rwc ((Get-SwitchState 2) -eq 'Off') 'cancel leaves autosync off'
Assert-Rwc ((Get-Hash $local2) -eq $emptyLocal2Hash) 'cancel leaves sav2 alone'

# Slot 2, accepted: the online campaigns reach the local file.
$dialog = Open-StartDialog 2
Find-RwcElement -Name 'Turn on Autosync' -ControlType Button -Scope $dialog | Invoke-RwcElement
Wait-Hash $local2 $online2Hash 'sav2 to match online_sav2'
Start-Sleep -Seconds 3
Assert-Rwc ((Get-SwitchState 2) -eq 'On') 'autosync is on for slot 2'
Assert-Rwc ((Get-Hash $online2) -eq $online2Hash) 'online_sav2 is unchanged'
Show-Element (Get-Switch 2)
Get-RwcTree -Name 'after-slot2-tree' | Out-Null
Save-RwcScreenshot -Name 'autosync-on-slot2' | Out-Null

# Slot 1, the other direction picked by hand: online_sav holds no campaign, and the user keeps it anyway.
$dialog = Open-StartDialog 1
Assert-Rwc (Test-Selected $dialog 'Local play  (sav)') 'slot 1 suggests the local file'
Find-RwcElement -Name 'Swap which save is kept' -ControlType Button -Scope $dialog | Invoke-RwcElement
Assert-Rwc (Test-Selected $dialog 'Online play  (online_sav)') 'the swap button picks the other side'
Get-RwcTree -Scope $dialog -Name 'start-dialog-slot1-tree' | Out-Null
$texts = Get-RwcText $dialog
Save-RwcScreenshot -Name 'autosync-start-slot1-other-way' -Window 'Turn on Autosync' | Out-Null
Assert-Rwc (@($texts | Where-Object { $_ -eq 'online_sav replaces sav.' }).Count -eq 1) 'picking the other side changes what is replaced'
Find-RwcElement -Name 'Local play  (sav)' -ControlType RadioButton -Scope $dialog | Select-RwcElement
Find-RwcElement -Name 'Turn on Autosync' -ControlType Button -Scope $dialog | Invoke-RwcElement
Wait-Hash $online $localHash 'online_sav to match sav'
Start-Sleep -Seconds 3

$kept = @(Get-ChildItem (Join-Path $p.Root 'backups') -Recurse -File -Filter 'online_sav' |
    Where-Object { (Get-Hash $_.FullName) -eq $oldOnlineHash })
Assert-Rwc ($kept.Count -ge 1) 'a backup holds the online_sav that autosync replaced'
$kept2 = @(Get-ChildItem (Join-Path $p.Root 'backups') -Recurse -File -Filter 'sav2' |
    Where-Object { (Get-Hash $_.FullName) -eq $emptyLocal2Hash })
Assert-Rwc ($kept2.Count -ge 1) 'a backup holds the sav2 that autosync replaced'

# online_sav replaced by a save with no campaign, as if written elsewhere. Copying it onto sav
# would drop sav's campaign, so autosync leaves both files alone and says why.
Copy-Item (Join-Path $fixtures 'online_sav.bin') $online -Force
Start-Sleep -Seconds 8
Assert-Rwc ((Get-Hash $local) -eq $localHash) 'sav keeps its campaign'
Show-Element (Get-Switch 1)
$texts = Get-RwcTree -Name 'after-conflict-tree'
Save-RwcScreenshot -Name 'autosync-refused' | Out-Null
Assert-Rwc (@($texts | Where-Object { $_ -like '*did not copy over it*' }).Count -ge 1) 'the slot says why it did not sync'

Stop-Rwc

# Started again, the switches are still on.
Start-Rwc | Out-Null
Assert-Rwc ((Get-SwitchState 1) -eq 'On') 'autosync is still on for slot 1 after a restart'
Assert-Rwc ((Get-SwitchState 2) -eq 'On') 'autosync is still on for slot 2 after a restart'
Stop-Rwc

# Light theme, and a slot whose online file does not exist yet: only the local file can be kept.
$settingsPath = Join-Path $p.AppData 'settings.json'
$settings = Get-Content $settingsPath -Raw | ConvertFrom-Json
$settings.theme = 'light'
$settings | ConvertTo-Json | Set-Content -Encoding utf8 $settingsPath
Copy-Item (Join-Path $fixtures 'sav2.bin') (Join-Path $p.Saves 'sav3') -Force
Start-Rwc | Out-Null
$dialog = Open-StartDialog 3
Get-RwcTree -Scope $dialog -Name 'start-dialog-slot3-tree' | Out-Null
$texts = Get-RwcText $dialog
Save-RwcScreenshot -Name 'autosync-start-slot3-light' -Window 'Turn on Autosync' | Out-Null
Assert-Rwc (Test-Selected $dialog 'Local play  (sav3)') 'the only file that exists is the one kept'
Assert-Rwc (-not (Find-RwcElement -Name 'Online play  (online_sav3)' -ControlType RadioButton -Scope $dialog).Current.IsEnabled) 'a file that does not exist cannot be kept'
Assert-Rwc (@($texts | Where-Object { $_ -eq 'sav3 is copied to online_sav3, which does not exist yet.' }).Count -eq 1) 'the dialog says the online file is created'
Find-RwcElement -Name 'Cancel' -ControlType Button -Scope $dialog | Invoke-RwcElement
Start-Sleep -Seconds 2
Assert-Rwc (-not (Test-Path (Join-Path $p.Saves 'online_sav3'))) 'cancel creates no file'
Stop-Rwc
