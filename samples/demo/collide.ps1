# Reproduces the "two developers add migrations at the same time" incident in a throwaway git repo,
# then runs rowlock pr-check on the branch that is now outdated.
#   ./collide.ps1 [path]          (uses `rowlock` from PATH; set $env:ROWLOCK_EXE to use another build)
param([string]$Path = (Join-Path ([IO.Path]::GetTempPath()) 'rowlock-collision-demo'))
$ErrorActionPreference = 'Stop'
$demo = $PSScriptRoot
$rowlock = if ($env:ROWLOCK_EXE) { $env:ROWLOCK_EXE } else { 'rowlock' }
# Work on the full path (a relative one would resolve inside the repo after Push-Location), but print the path as given.
$repo = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)

function Invoke-DemoGit {
    # git writes progress to stderr; judge it by its exit code, not by stderr.
    $ErrorActionPreference = 'Continue'
    $output = & git.exe -c user.name=Demo -c user.email=demo@example.com -c commit.gpgsign=false -c core.autocrlf=false @args 2>&1
    if ($LASTEXITCODE) { throw "git $args failed: $output" }
}
function Overlay([string]$branchDir) { Copy-Item (Join-Path $demo "collision/$branchDir/Orders.Api/*") (Join-Path $repo 'Orders.Api') -Recurse -Force }

if (Test-Path $repo) { Get-ChildItem $repo -Recurse -Force | ForEach-Object { $_.Attributes = 'Normal' }; Remove-Item $repo -Recurse -Force }
New-Item -ItemType Directory (Join-Path $repo 'Orders.Api') | Out-Null
Copy-Item (Join-Path $demo 'Orders.Api/*.cs'), (Join-Path $demo 'Orders.Api/Orders.Api.csproj') (Join-Path $repo 'Orders.Api')
Copy-Item (Join-Path $demo 'Orders.Api/Migrations') (Join-Path $repo 'Orders.Api') -Recurse
Set-Content (Join-Path $repo '.gitignore') "bin/`nobj/"

Push-Location $repo
try {
    Invoke-DemoGit init -q -b main
    Invoke-DemoGit add -A; Invoke-DemoGit commit -q -m "Orders.Api with six migrations"

    # Developer A starts a branch and adds a migration...
    Invoke-DemoGit checkout -q -b feature/refunds
    Overlay 'feature-refunds'; Invoke-DemoGit add -A; Invoke-DemoGit commit -q -m "Add refunds"

    # ...while developer B adds one too, and B's PR is merged first (squash merge, PR #12).
    Invoke-DemoGit checkout -q main; Invoke-DemoGit checkout -q -b team/order-priority
    Overlay 'team-order-priority'; Invoke-DemoGit add -A; Invoke-DemoGit commit -q -m "Add order priority"
    Invoke-DemoGit checkout -q main; Invoke-DemoGit merge -q --squash team/order-priority; Invoke-DemoGit commit -q -m "Add order priority (#12)"

    # Developer A opens a PR. Git would merge it without a conflict.
    Invoke-DemoGit checkout -q feature/refunds
    Write-Host "Repo: $Path (branch feature/refunds, base main)`n"
    Write-Host "> rowlock pr-check --base main --project Orders.Api --lock-rules --provider sqlserver`n"
    & $rowlock pr-check --base main --project Orders.Api --lock-rules --provider sqlserver
    & $rowlock pr-check --base main --project Orders.Api --lock-rules --provider sqlserver --format markdown | Set-Content -Encoding utf8 (Join-Path $repo 'pr-comment.md')
    Write-Host "`nThe PR comment the GitHub Action would post: $(Join-Path $Path 'pr-comment.md')"
}
finally { Pop-Location }
