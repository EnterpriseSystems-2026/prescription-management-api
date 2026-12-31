# Run in a dedicated pwsh process. The provisioner supplies five independent grants.
param(
    [Parameter(Mandatory)] [string] $Data,
    [Parameter(Mandatory)] [hashtable] $Workers
)
$ErrorActionPreference = 'Stop'
$tool = Join-Path $PSScriptRoot 'bin/Release/net10.0/PrescriptionManagement.Fixtures.dll'
if (!(Test-Path -LiteralPath $tool)) { throw 'Build Release first.' }
$clock = '2027-01-15T09:12:43Z'
$uuid = $env:PMS_FIXTURE_UUID
$env:PMS_FIXTURE_STAFF_PASSWORD = [guid]::NewGuid().ToString('N')
function Select-FixtureWorker([string] $Id) {
    $env:PMS_FIXTURE_WORKER = $Id
    $env:PMS_FIXTURE_OWNER = $Workers[$Id].Owner
    $env:PMS_FIXTURE_PASSWORD = $Workers[$Id].Password
}
function Invoke-FixtureCheck {
    param([string[]] $Arguments, [switch] $Reject)
    $result = & dotnet $tool @Arguments 2>&1
    if ($Reject) {
        if ($LASTEXITCODE -ne 1) { throw "Expected refusal of $($Arguments[0])" }
    } elseif ($LASTEXITCODE -ne 0) {
        throw ($result -join ' ')
    } else { $result }
}

try {
    Select-FixtureWorker a
    Invoke-FixtureCheck @('create', 'counter', 'not-utc', $Data) -Reject
    Invoke-FixtureCheck @('create', 'mixed', $clock, $Data) -Reject
    Invoke-FixtureCheck @('create', 'counter', $clock, $Data)
    Invoke-FixtureCheck @('create', 'reporting', $clock, $Data) -Reject
    Invoke-FixtureCheck @('reset') -Reject
    Select-FixtureWorker b
    Invoke-FixtureCheck @('create', 'reporting', '2027-01-17T09:12:43Z', $Data)
    $env:PMS_FIXTURE_OWNER = $Workers.a.Owner
    Invoke-FixtureCheck @('retire') -Reject
    Select-FixtureWorker b
    $env:PMS_FIXTURE_UUID = [guid]::NewGuid().ToString()
    Invoke-FixtureCheck @('retire') -Reject
    $env:PMS_FIXTURE_UUID = $uuid
    $env:PMS_FIXTURE_ENV = 'hosted'
    Invoke-FixtureCheck @('retire') -Reject
    $env:PMS_FIXTURE_ENV = 'local-disposable'
    Invoke-FixtureCheck @('verify')
    Select-FixtureWorker a
    Invoke-FixtureCheck @('verify')
    Invoke-FixtureCheck @('retire')
    Invoke-FixtureCheck @('retire') -Reject
    Select-FixtureWorker b
    Invoke-FixtureCheck @('verify')
    Invoke-FixtureCheck @('retire')
    foreach ($id in 'c','d','e') {
        Select-FixtureWorker $id
        $profile = @{c='counter'; d='access'; e='lookup'}[$id]
        $selectedClock = if ($id -eq 'd') { '2027-01-14T09:12:43Z' } else { $clock }
        Invoke-FixtureCheck @('create', $profile, $selectedClock, $Data)
        Invoke-FixtureCheck @('verify')
        Invoke-FixtureCheck @('retire')
    }
} finally {
    $env:PMS_FIXTURE_UUID = $uuid
    Remove-Item Env:PMS_FIXTURE_STAFF_PASSWORD,Env:PMS_FIXTURE_OWNER,Env:PMS_FIXTURE_PASSWORD,Env:PMS_FIXTURE_WORKER -ErrorAction SilentlyContinue
}
