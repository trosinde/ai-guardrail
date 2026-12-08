#Requires -Version 7.0
<#
.SYNOPSIS
  Read-only audit of the GitHub repository against the desired state (OpenSpec change setup-repository).
.DESCRIPTION
  Prints one line per checked setting: "OK <name>" or "DIFF <name> expected=<value> actual=<value>",
  then a summary. Exit code 0 when everything matches, 1 on any deviation.
.EXAMPLE
  pwsh ./build/Test-RepositorySetup.ps1
  pwsh ./build/Test-RepositorySetup.ps1 -Repository trosinde/AzDO-mcp
#>
[CmdletBinding()]
param(
    [string] $Repository = 'trosinde/ai-guardrail'
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RepositoryState.ps1')

function Get-RepositoryAudit {
    param([Parameter(Mandatory)] [string] $Repository)

    $results = [System.Collections.Generic.List[object]]::new()
    function Add-Check([string] $Name, $Expected, $Actual) {
        $e = if ($Expected -is [string] -or $Expected -is [bool] -or $Expected -is [int]) { "$Expected".ToLowerInvariant() } else { ConvertTo-CanonicalJson $Expected }
        $a = if ($null -eq $Actual) { '<missing>' } elseif ($Actual -is [string] -or $Actual -is [bool] -or $Actual -is [int] -or $Actual -is [long]) { "$Actual".ToLowerInvariant() } else { ConvertTo-CanonicalJson $Actual }
        $results.Add([pscustomobject]@{ Name = $Name; Expected = $e; Actual = $a; Ok = ($e -eq $a) })
    }
    function Get-Prop($obj, [string] $name) {
        if ($null -eq $obj -or $obj -is [string]) { return $null }
        $p = $obj.PSObject.Properties[$name]
        if ($p) { return $p.Value } else { return $null }
    }

    $repo = Invoke-GhApi "repos/$Repository"
    foreach ($k in $script:DesiredRepo.Keys) { Add-Check "repo.$k" $script:DesiredRepo[$k] (Get-Prop $repo $k) }

    $sec = Get-Prop $repo 'security_and_analysis'
    foreach ($k in $script:DesiredSecurity.Keys) { Add-Check "security.$k" $script:DesiredSecurity[$k] (Get-Prop (Get-Prop $sec $k) 'status') }

    $alerts = Invoke-GhApi "repos/$Repository/vulnerability-alerts" -AllowNotFound
    Add-Check 'security.vulnerability_alerts' 'enabled' ($(if ($alerts -eq 'NOT_FOUND') { 'disabled' } else { 'enabled' }))

    $pvr = Invoke-GhApi "repos/$Repository/private-vulnerability-reporting"
    Add-Check 'security.private_vulnerability_reporting' $true (Get-Prop $pvr 'enabled')

    $act = Invoke-GhApi "repos/$Repository/actions/permissions"
    foreach ($k in $script:DesiredActions.Keys) { Add-Check "actions.$k" $script:DesiredActions[$k] (Get-Prop $act $k) }

    $wf = Invoke-GhApi "repos/$Repository/actions/permissions/workflow"
    foreach ($k in $script:DesiredWorkflow.Keys) { Add-Check "actions.workflow.$k" $script:DesiredWorkflow[$k] (Get-Prop $wf $k) }

    try {
        $fork = Invoke-GhApi "repos/$Repository/actions/permissions/fork-pr-contributor-approval"
        Add-Check 'actions.fork_pr_contributor_approval' $script:DesiredForkApproval (Get-Prop $fork 'approval_policy')
    } catch {
        Add-Check 'actions.fork_pr_contributor_approval' $script:DesiredForkApproval "<unreadable: $($_.Exception.Message -replace '\s+', ' ')>"
    }

    $rulesets = @(Invoke-GhApi "repos/$Repository/rulesets?includes_parents=false" | Where-Object { $_.name -eq $script:RulesetName })
    Add-Check 'ruleset.count' 1 $rulesets.Count
    if ($rulesets.Count -ge 1) {
        $rs = Invoke-GhApi "repos/$Repository/rulesets/$($rulesets[0].id)"
        foreach ($k in 'target', 'enforcement') { Add-Check "ruleset.$k" $script:DesiredRuleset[$k] (Get-Prop $rs $k) }
        Add-Check 'ruleset.conditions' $script:DesiredRuleset.conditions (Get-Prop $rs 'conditions')
        Add-Check 'ruleset.bypass_actors' $script:DesiredRuleset.bypass_actors @(Get-Prop $rs 'bypass_actors')
        $actualRules = @(Get-Prop $rs 'rules')
        foreach ($rule in $script:DesiredRuleset.rules) {
            $match = $actualRules | Where-Object { $_.type -eq $rule.type } | Select-Object -First 1
            $exp = if ($rule.Contains('parameters')) { $rule.parameters } else { 'present' }
            $got = if ($null -eq $match) { $null } elseif ($rule.Contains('parameters')) { Get-Prop $match 'parameters' } else { 'present' }
            Add-Check "ruleset.rule.$($rule.type)" $exp $got
        }
        $extra = @($actualRules | Where-Object { $_.type -notin $script:DesiredRuleset.rules.type } | ForEach-Object type)
        Add-Check 'ruleset.rule.<unexpected>' 'none' ($(if ($extra) { $extra -join ',' } else { 'none' }))
    }
    return $results
}

function Write-RepositoryAudit {
    param([Parameter(Mandatory)] [object[]] $Results)
    foreach ($r in $Results) {
        if ($r.Ok) { Write-Host "OK   $($r.Name)" }
        else { Write-Host "DIFF $($r.Name) expected=$($r.Expected) actual=$($r.Actual)" }
    }
    $diff = @($Results | Where-Object { -not $_.Ok }).Count
    Write-Host ''
    Write-Host ("Summary: {0} checked, {1} OK, {2} DIFF" -f $Results.Count, ($Results.Count - $diff), $diff)
    return $diff
}

# Run only when invoked as a script, not when dot-sourced by Setup-Repository.ps1.
if ($MyInvocation.InvocationName -ne '.') {
    Assert-Gh
    Write-Host "Audit of $Repository"
    $diff = Write-RepositoryAudit (Get-RepositoryAudit $Repository)
    exit ($(if ($diff -eq 0) { 0 } else { 1 }))
}
