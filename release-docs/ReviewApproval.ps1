# Editor: YRT-GPT. Validate a recorded human review against the exact x64 payload.
function Read-X64ReviewApproval {
    param(
        [Parameter(Mandatory=$true)][string]$ApprovalPath,
        [Parameter(Mandatory=$true)][string]$ApplicationSha256
    )
    $json=Get-Content -LiteralPath $ApprovalPath -Raw -Encoding UTF8
    $review=if((Get-Command ConvertFrom-Json).Parameters.ContainsKey('DateKind')) {
        ConvertFrom-Json -InputObject $json -DateKind String
    } else {
        ConvertFrom-Json -InputObject $json
    }
    if($review.schemaVersion -ne 1 -or $review.applicationVersion -ne '1.4.0' -or
       $review.targetArchitecture -ne 'x64' -or $review.applicationSha256 -ne $ApplicationSha256 -or
       $review.uiApproved -isnot [bool] -or -not $review.uiApproved -or
       $review.featuresApproved -isnot [bool] -or -not $review.featuresApproved){
        throw 'The user must approve the final UI and functions for these exact x64 application bytes before delivery.'
    }
    $approvedAt=[DateTimeOffset]::MinValue
    $style=[System.Globalization.DateTimeStyles]::None
    if([string]$review.approvedAtUtc -notmatch '(?:Z|[+]00:00)$' -or
       -not [DateTimeOffset]::TryParse([string]$review.approvedAtUtc,[System.Globalization.CultureInfo]::InvariantCulture,$style,[ref]$approvedAt) -or
       $approvedAt.Offset -ne [TimeSpan]::Zero -or $approvedAt -gt [DateTimeOffset]::UtcNow.AddMinutes(5)){
        throw 'Record the actual approval time as a UTC ISO 8601 timestamp.'
    }
    $result = [ordered]@{
        schemaVersion=1
        applicationVersion='1.4.0'
        targetArchitecture='x64'
        applicationSha256=$ApplicationSha256.ToUpperInvariant()
        uiApproved=$true
        featuresApproved=$true
        approvedAtUtc=$approvedAt.ToString('o')
    }
    if($review.reviewedTrialSha256){
        if($review.reviewedTrialSha256 -notmatch '^[0-9A-F]{64}$' -or
           $review.dateOnlyProductionInputsVerified -ne $true -or [int]$review.unchangedProductionInputs -lt 1 -or
           [string]::IsNullOrWhiteSpace($review.reviewScope) -or [string]::IsNullOrWhiteSpace($review.approvalTimestampMeaning)){
            throw 'The trial approval must identify the dates-only rebuild and observed approval time.'
        }
        $result.reviewedTrialSha256=$review.reviewedTrialSha256
        $result.dateOnlyProductionInputsVerified=$true
        $result.unchangedProductionInputs=$review.unchangedProductionInputs
        $result.reviewScope=$review.reviewScope
        $result.approvalTimestampMeaning=$review.approvalTimestampMeaning
        $result.reviewSource=$review.reviewSource
    }
    return $result
}
