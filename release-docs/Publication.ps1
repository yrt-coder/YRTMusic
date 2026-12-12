# The changelog is the single source for the current release date in every package.
function Read-YrtPublication($History) {
    $version = [string]$History.currentVersion
    if($version -notin @('1.4.0','1.4.1')){throw 'Unexpected release version.'}
    $records = @($History.entries | Where-Object version -eq $version)
    if($records.Count -ne 1){throw 'The changelog must contain exactly one current version.'}
    $entry = $records[0]
    if($History.publicationStatus -eq 'unpublished' -and $null -eq $History.releaseDate -and
       $entry.status -eq 'candidate' -and $null -eq $entry.date){
        return [ordered]@{status='unpublished';date=$null;publishedAtUtc=$null;releaseId=$null;published=$false}
    }
    $timestamp = [DateTimeOffset]::MinValue
    $culture = [Globalization.CultureInfo]::InvariantCulture
    $style = [Globalization.DateTimeStyles]::AssumeUniversal
    if($History.publicationStatus -ne 'published' -or $entry.status -ne 'published' -or
       [long]$entry.githubReleaseId -le 0 -or $entry.source -ne ('https://github.com/yrt-coder/YRTMusic/releases/tag/v'+$version) -or
       -not [DateTimeOffset]::TryParseExact([string]$entry.publishedAtUtc,'yyyy-MM-ddTHH:mm:ssZ',$culture,$style,[ref]$timestamp) -or
       $timestamp -gt [DateTimeOffset]::UtcNow -or $entry.date -ne $History.releaseDate -or
       $timestamp.ToOffset([TimeSpan]::FromHours(8)).ToString('yyyy-MM-dd',$culture) -ne $History.releaseDate){
        throw 'The changelog must identify the same formal GitHub release and its publication date in Asia/Shanghai.'
    }
    return [ordered]@{status='published';date=[string]$History.releaseDate;publishedAtUtc=[string]$entry.publishedAtUtc;releaseId=[long]$entry.githubReleaseId;published=$true}
}
