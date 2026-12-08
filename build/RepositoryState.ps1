#Requires -Version 7.0
# Desired state of the GitHub repository (OpenSpec change setup-repository, design D1).
# Values read from trosinde/AzDO-mcp with the GitHub API on 2026-12-08. Dot-sourced by
# Setup-Repository.ps1 and Test-RepositorySetup.ps1.

Set-StrictMode -Version Latest

# GitHub Actions app id: required checks must come from Actions (design D2).
$script:GitHubActionsAppId = 15368

$script:DesiredRepo = [ordered]@{
    visibility                  = 'public'
    allow_squash_merge          = $true
    allow_merge_commit          = $false
    allow_rebase_merge          = $false
    allow_auto_merge            = $false
    squash_merge_commit_title   = 'PR_TITLE'
    squash_merge_commit_message = 'PR_BODY'
    delete_branch_on_merge      = $true
    has_issues                  = $true
    has_wiki                    = $false
    has_projects                = $false
    has_discussions             = $false
    web_commit_signoff_required = $false
}

$script:DesiredSecurity = [ordered]@{
    dependabot_security_updates           = 'enabled'
    secret_scanning                       = 'enabled'
    secret_scanning_push_protection       = 'enabled'
    secret_scanning_validity_checks       = 'disabled'
    secret_scanning_non_provider_patterns = 'disabled'
}

$script:DesiredActions = [ordered]@{
    enabled              = $true
    allowed_actions      = 'all'
    sha_pinning_required = $false
}

$script:DesiredWorkflow = [ordered]@{
    default_workflow_permissions     = 'read'
    can_approve_pull_request_reviews = $false
}

$script:DesiredForkApproval = 'first_time_contributors'

$script:RulesetName = 'main protection'

$script:DesiredRuleset = [ordered]@{
    name          = $script:RulesetName
    target        = 'branch'
    enforcement   = 'active'
    conditions    = [ordered]@{ ref_name = [ordered]@{ include = @('~DEFAULT_BRANCH'); exclude = @() } }
    bypass_actors = @(
        # actor_id 5 = repository role "Admin"
        [ordered]@{ actor_id = 5; actor_type = 'RepositoryRole'; bypass_mode = 'pull_request' }
    )
    rules         = @(
        [ordered]@{ type = 'deletion' }
        [ordered]@{ type = 'non_fast_forward' }
        [ordered]@{
            type       = 'pull_request'
            parameters = [ordered]@{
                allowed_merge_methods                         = @('squash')
                dismiss_stale_reviews_on_push                 = $true
                require_code_owner_review                     = $false
                require_extra_approval_for_unattributed_changes = $true
                require_last_push_approval                    = $true
                required_approving_review_count               = 1
                required_review_thread_resolution             = $true
                required_reviewers                            = @()
            }
        }
        [ordered]@{
            type       = 'required_status_checks'
            parameters = [ordered]@{
                do_not_enforce_on_create             = $false
                strict_required_status_checks_policy = $true
                required_status_checks               = @(
                    [ordered]@{ context = 'Build and test (Windows)'; integration_id = $script:GitHubActionsAppId }
                    [ordered]@{ context = 'OpenSpec validate'; integration_id = $script:GitHubActionsAppId }
                )
            }
        }
    )
}

function Assert-Gh {
    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
        throw 'GitHub CLI "gh" not found. Install it and run "gh auth login".'
    }
    $status = & gh auth status 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) { throw "gh is not logged in. Run 'gh auth login'.`n$status" }
    if ($status -notmatch "'repo'") { throw "The gh token lacks the 'repo' scope. Run 'gh auth refresh -s repo'." }
}

# Calls the GitHub API. Returns the parsed JSON, $null for an empty body, or throws.
# -AllowNotFound returns the marker 'NOT_FOUND' for HTTP 404 instead of throwing.
function Invoke-GhApi {
    param(
        [Parameter(Mandatory)] [string] $Path,
        [string] $Method = 'GET',
        [object] $Body,
        [switch] $AllowNotFound
    )
    $ghArgs = @('api', '-X', $Method, '-H', 'Accept: application/vnd.github+json', $Path)
    if ($null -ne $Body) {
        $json = $Body | ConvertTo-Json -Depth 20 -Compress
        $out = $json | & gh @ghArgs --input - 2>&1
    } else {
        $out = & gh @ghArgs 2>&1
    }
    $text = ($out | Out-String).Trim()
    if ($LASTEXITCODE -ne 0) {
        if ($AllowNotFound -and $text -match 'HTTP 404') { return 'NOT_FOUND' }
        throw "gh api $Method $Path failed: $text"
    }
    if ([string]::IsNullOrWhiteSpace($text)) { return $null }
    return $text | ConvertFrom-Json -Depth 20
}

# Canonical JSON for comparisons: keys sorted, arrays of rules sorted by type.
function ConvertTo-CanonicalJson {
    param([object] $Value)
    function Sort-Node($node) {
        if ($null -eq $node) { return $null }
        if ($node -is [System.Collections.IDictionary]) {
            $o = [ordered]@{}
            foreach ($k in ($node.Keys | Sort-Object)) { $o[$k] = Sort-Node $node[$k] }
            return $o
        }
        if ($node -is [pscustomobject]) {
            $o = [ordered]@{}
            foreach ($p in ($node.PSObject.Properties.Name | Sort-Object)) { $o[$p] = Sort-Node $node.$p }
            return $o
        }
        if ($node -is [System.Collections.IEnumerable] -and $node -isnot [string]) {
            return , @($node | ForEach-Object { Sort-Node $_ })
        }
        return $node
    }
    return (Sort-Node $Value) | ConvertTo-Json -Depth 20 -Compress
}
