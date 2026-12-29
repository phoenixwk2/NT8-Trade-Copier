<#
.SYNOPSIS
  Protects main and the version tags on GitHub with rulesets. Safe to run again: it updates the rulesets it made.

.DESCRIPTION
  main:     cannot be deleted or force-pushed.
  v* tags:  cannot be deleted, moved or overwritten. New ones can still be pushed.
  Nobody is on the bypass list, so the rules apply to the owner too.

  Needs the GitHub CLI, signed in as an admin of the repository.

.PARAMETER RequirePullRequest
  Also refuses direct pushes to main: changes then arrive only through a pull request. No approval is required.

.PARAMETER DryRun
  Prints what would be sent and changes nothing.
#>
param(
    [string]$Repo = 'phoenixwk2/NT8-Trade-Copier',
    [switch]$RequirePullRequest,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'

$mainRules = @(
    @{ type = 'deletion' },
    @{ type = 'non_fast_forward' }
)
if ($RequirePullRequest) {
    $mainRules += @{ type = 'pull_request'; parameters = @{
        required_approving_review_count   = 0
        dismiss_stale_reviews_on_push     = $false
        require_code_owner_review         = $false
        require_last_push_approval        = $false
        required_review_thread_resolution = $false
    } }
}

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

Write-Host "`nRules now in force on main:"
gh api "repos/$Repo/rules/branches/main" --jq '.[].type'
