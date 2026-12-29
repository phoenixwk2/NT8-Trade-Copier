<#
.SYNOPSIS
  Protects main and the version tags on GitHub with rulesets. Safe to run again: it updates the rulesets it made.

.DESCRIPTION
  main:     no direct pushes, so changes arrive only through a pull request that someone with write access merges.
            It cannot be deleted or force-pushed. No approval is required. The CI test job must pass first.
  pull requests: only collaborators can open them.
  v* tags:  cannot be deleted, moved or overwritten. New ones can still be pushed.
  security: Dependabot alerts and security updates, secret scanning and push protection are turned on.
  Nobody is on the bypass list, so the rules apply to the owner too.

  Needs the GitHub CLI, signed in as an admin of the repository.

.PARAMETER AllowOutsidePullRequests
  Lets anyone open a pull request. They still cannot merge it.

.PARAMETER DryRun
  Prints what would be sent and changes nothing.
#>
param(
    [string]$Repo = 'phoenixwk2/NT8-Trade-Copier',
    [switch]$AllowOutsidePullRequests,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'

$mainRules = @(
    @{ type = 'deletion' },
    @{ type = 'non_fast_forward' },
    @{ type = 'pull_request'; parameters = @{
        required_approving_review_count   = 0
        dismiss_stale_reviews_on_push     = $false
        require_code_owner_review         = $false
        require_last_push_approval        = $false
        required_review_thread_resolution = $false
    } },
    # The job in .github/workflows/ci.yml. 15368 is GitHub Actions, so nothing else can report it.
    @{ type = 'required_status_checks'; parameters = @{
        strict_required_status_checks_policy = $false
        required_status_checks = @( @{ context = 'test'; integration_id = 15368 } )
    } }
)
$policy = if ($AllowOutsidePullRequests) { 'all' } else { 'collaborators_only' }

$rulesets = @(
    @{
        name = 'Protect main'; target = 'branch'; enforcement = 'active'; bypass_actors = @()
        conditions = @{ ref_name = @{ include = @('refs/heads/main'); exclude = @() } }
        rules = $mainRules
    },
    @{
        name = 'Protect version tags'; target = 'tag'; enforcement = 'active'; bypass_actors = @()
        conditions = @{ ref_name = @{ include = @('refs/tags/v*'); exclude = @() } }
        rules = @( @{ type = 'deletion' }, @{ type = 'non_fast_forward' }, @{ type = 'update' } )
    }
)

if ($DryRun) {
    foreach ($r in $rulesets) { $r | ConvertTo-Json -Depth 6 }
    Write-Host "Who can open pull requests: $policy"
    Write-Host "Would turn on: Dependabot alerts and security updates, secret scanning, push protection"
    return
}

$json = gh api "repos/$Repo/rulesets"
if ($LASTEXITCODE -ne 0) { throw "Could not read the rulesets of $Repo." }
$existing = $json | ConvertFrom-Json

foreach ($r in $rulesets) {
    $old = $existing | Where-Object { $_.name -eq $r.name }
    if ($old) { $method = 'PUT'; $url = "repos/$Repo/rulesets/$($old.id)" }
    else      { $method = 'POST'; $url = "repos/$Repo/rulesets" }

    $r | ConvertTo-Json -Depth 6 | gh api --method $method $url --input - --silent
    if ($LASTEXITCODE -ne 0) { throw "Could not save the ruleset '$($r.name)'." }
    Write-Host "Saved: $($r.name)"
}

gh api --method PATCH "repos/$Repo" -f "pull_request_creation_policy=$policy" --silent
if ($LASTEXITCODE -ne 0) { throw "Could not set who can open pull requests." }
Write-Host "Saved: pull requests can be opened by $policy"

gh api --method PUT "repos/$Repo/vulnerability-alerts" --silent
if ($LASTEXITCODE -ne 0) { throw "Could not turn on Dependabot alerts." }
gh api --method PUT "repos/$Repo/automated-security-fixes" --silent
if ($LASTEXITCODE -ne 0) { throw "Could not turn on Dependabot security updates." }
@{ security_and_analysis = @{
    secret_scanning                 = @{ status = 'enabled' }
    secret_scanning_push_protection = @{ status = 'enabled' }
} } | ConvertTo-Json -Depth 4 | gh api --method PATCH "repos/$Repo" --input - --silent
if ($LASTEXITCODE -ne 0) { throw "Could not turn on secret scanning." }
Write-Host "Saved: Dependabot alerts and security updates, secret scanning, push protection"

Write-Host "`nRules now in force on main:"
gh api "repos/$Repo/rules/branches/main" --jq '.[].type'
