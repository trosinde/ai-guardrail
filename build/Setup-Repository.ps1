#Requires -Version 7.0
<#
.SYNOPSIS
  Brings the GitHub repository to the desired state of OpenSpec change setup-repository and proves it.
.DESCRIPTION
  Applies repository settings, security features, Actions settings and the ruleset "main protection",
  creates the code signing certificate and the signing secrets (any system), then runs the audit
  (Test-RepositorySetup.ps1). Idempotent: safe to run again.
  Exit codes: 0 everything matches, 1 deviations or a failed signing step.
.PARAMETER SkipSigning
  Apply and audit the GitHub settings only.
.PARAMETER SigningOnly
  Create or reuse the certificate and set the secrets only.
.PARAMETER RenewCertificate
  Create a new certificate and overwrite the secrets even if both already exist.
.EXAMPLE
  pwsh ./build/Setup-Repository.ps1 -WhatIf
  pwsh ./build/Setup-Repository.ps1 -SkipSigning
  pwsh ./build/Setup-Repository.ps1 -SigningOnly
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string] $Repository = 'trosinde/ai-guardrail',
    [switch] $SkipSigning,
    [switch] $SigningOnly,
    [switch] $RenewCertificate
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RepositoryState.ps1')
. (Join-Path $PSScriptRoot 'Test-RepositorySetup.ps1') -Repository $Repository

$CertSubject = 'CN=AI Guardrail Monitor'
$CerPath = Join-Path $PSScriptRoot 'signing/AiGuardrail.cer'
$SecretNames = 'SIGNING_PFX_BASE64', 'SIGNING_PFX_PASSWORD'

if ($SkipSigning -and $SigningOnly) { throw 'Use either -SkipSigning or -SigningOnly, not both.' }

function Set-GhState {
    param([string] $What, [string] $Path, [string] $Method, [object] $Body)
    if ($PSCmdlet.ShouldProcess("$Repository", $What)) {
        Invoke-GhApi -Path $Path -Method $Method -Body $Body | Out-Null
        Write-Host "Applied: $What"
    }
}

function Set-GitHubSettings {
    $body = [ordered]@{}
    foreach ($k in $script:DesiredRepo.Keys) { if ($k -ne 'visibility') { $body[$k] = $script:DesiredRepo[$k] } }
    $body.visibility = $script:DesiredRepo.visibility
    Set-GhState 'repository settings' "repos/$Repository" PATCH $body

    # Dependabot security updates need vulnerability alerts first.
    Set-GhState 'vulnerability alerts' "repos/$Repository/vulnerability-alerts" PUT $null
    $sec = [ordered]@{}
    foreach ($k in $script:DesiredSecurity.Keys) { $sec[$k] = @{ status = $script:DesiredSecurity[$k] } }
    Set-GhState 'security features' "repos/$Repository" PATCH ([ordered]@{ security_and_analysis = $sec })
    Set-GhState 'private vulnerability reporting' "repos/$Repository/private-vulnerability-reporting" PUT $null

    Set-GhState 'Actions permissions' "repos/$Repository/actions/permissions" PUT $script:DesiredActions
    Set-GhState 'Actions workflow token' "repos/$Repository/actions/permissions/workflow" PUT $script:DesiredWorkflow
    try {
        Set-GhState 'fork pull request approval' "repos/$Repository/actions/permissions/fork-pr-contributor-approval" PUT @{ approval_policy = $script:DesiredForkApproval }
    } catch {
        Write-Warning "Could not set fork pull request approval ($($_.Exception.Message)). Set it manually: Settings > Actions > General > 'Approval for running fork pull request workflows from contributors' > 'Require approval for first-time contributors'."
    }

    $existing = @(Invoke-GhApi "repos/$Repository/rulesets?includes_parents=false" | Where-Object { $_.name -eq $script:RulesetName })
    if ($existing.Count -gt 1) {
        throw "Found $($existing.Count) rulesets named '$($script:RulesetName)'. Remove the extra ones manually, then run again."
    }
    if ($existing.Count -eq 1) {
        Set-GhState "update ruleset '$($script:RulesetName)'" "repos/$Repository/rulesets/$($existing[0].id)" PUT $script:DesiredRuleset
    } else {
        Set-GhState "create ruleset '$($script:RulesetName)'" "repos/$Repository/rulesets" POST $script:DesiredRuleset
    }
}

# Design D4: certificate built in memory with .NET, same on Windows, Linux and macOS.
# The private key leaves the process only through the two secrets (stdin of gh).
function Set-SigningCertificate {
    $secrets = @(& gh secret list -R $Repository --json name --jq '.[].name' 2>$null)
    $haveSecrets = @($SecretNames | Where-Object { $_ -in $secrets }).Count -eq $SecretNames.Count

    if ($haveSecrets -and -not $RenewCertificate) {
        if (-not (Test-Path $CerPath)) {
            Write-Host 'Signing secrets exist but build/signing/AiGuardrail.cer is missing – pass -RenewCertificate'
            return $false
        }
        $pub = [Security.Cryptography.X509Certificates.X509Certificate2]::new($CerPath)
        if ($pub.NotAfter -gt (Get-Date)) {
            Write-Host "Signing certificate: reused $($pub.Thumbprint) (valid until $($pub.NotAfter.ToString('yyyy-MM-dd'))); secrets unchanged."
            return $true
        }
        Write-Host "Signing certificate $($pub.Thumbprint) expired on $($pub.NotAfter.ToString('yyyy-MM-dd')) – creating a new one."
    }
    if (-not $PSCmdlet.ShouldProcess($Repository, "create certificate '$CertSubject' and set $($SecretNames -join ', ')")) { return $true }

    $cert = New-CodeSigningCertificate
    $password = $null; $pfxBase64 = $null; $pfx = $null
    try {
        $password = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
        $pfx = $cert.Export([Security.Cryptography.X509Certificates.X509ContentType]::Pkcs12, $password)
        $pfxBase64 = [Convert]::ToBase64String($pfx)
        # Secrets only via stdin, never as command-line arguments, files or output.
        $pfxBase64 | & gh secret set SIGNING_PFX_BASE64 -R $Repository | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'gh secret set SIGNING_PFX_BASE64 failed.' }
        $password | & gh secret set SIGNING_PFX_PASSWORD -R $Repository | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'gh secret set SIGNING_PFX_PASSWORD failed.' }
    } finally {
        if ($pfx) { [Array]::Clear($pfx, 0, $pfx.Length) }
        $password = $null; $pfxBase64 = $null
    }

    New-Item -ItemType Directory -Force -Path (Split-Path $CerPath) | Out-Null
    [IO.File]::WriteAllBytes($CerPath, $cert.Export([Security.Cryptography.X509Certificates.X509ContentType]::Cert))
    Write-Host "Signing certificate: created $($cert.Thumbprint) (valid until $($cert.NotAfter.ToString('yyyy-MM-dd'))); secrets set."
    Write-Host "Public certificate written to $CerPath"
    Write-Host 'Next: commit build/signing/AiGuardrail.cer and add the thumbprint to SECURITY.md.'
    $cert.Dispose()
    return $true
}

# Self-signed code signing certificate, RSA 3072, SHA-256, 3 years; never stored in a certificate store.
function New-CodeSigningCertificate {
    $rsa = [Security.Cryptography.RSA]::Create(3072)
    try {
        $req = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
            $CertSubject, $rsa, [Security.Cryptography.HashAlgorithmName]::SHA256,
            [Security.Cryptography.RSASignaturePadding]::Pkcs1)
        $req.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($false, $false, 0, $true))
        $req.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new(
            [Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature, $true))
        $eku = [Security.Cryptography.OidCollection]::new()
        $eku.Add([Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.3', 'Code Signing')) | Out-Null
        $req.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($eku, $false))
        $req.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509SubjectKeyIdentifierExtension]::new($req.PublicKey, $false))
        $now = [DateTimeOffset]::UtcNow
        return $req.CreateSelfSigned($now.AddMinutes(-5), $now.AddYears(3))
    } finally {
        $rsa.Dispose()
    }
}

Assert-Gh
Write-Host "Setup of $Repository"
$signingFailed = $false

if (-not $SigningOnly) { Set-GitHubSettings }
if (-not $SkipSigning) { $signingFailed = -not (Set-SigningCertificate) }

Write-Host ''
$diff = Write-RepositoryAudit (Get-RepositoryAudit $Repository)
if (-not $SkipSigning -and -not $WhatIfPreference) {
    $secrets = @(& gh secret list -R $Repository --json name --jq '.[].name' 2>$null)
    foreach ($s in $SecretNames) {
        if ($s -in $secrets) { Write-Host "OK   secret.$s" }
        else { $diff++; Write-Host "DIFF secret.$s expected=set actual=<missing>" }
    }
}
if ($diff -gt 0 -or $signingFailed) { exit 1 }
exit 0
