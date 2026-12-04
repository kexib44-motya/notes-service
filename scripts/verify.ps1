param(
    [string]$BaseUrl,
    [string]$EvidencePath,
    [switch]$ApiOnly
)

$ErrorActionPreference = 'Stop'
if (-not $BaseUrl) {
    if ($ApiOnly) { throw 'Specify -BaseUrl with -ApiOnly.' }
    $port = docker compose port gateway 8080
    if ($LASTEXITCODE -ne 0 -or "$port" -notmatch ':(\d+)$') {
        throw 'Run docker compose up --build -d from the project directory first.'
    }
    $BaseUrl = "http://127.0.0.1:$($Matches[1])"
}
$BaseUrl = $BaseUrl.TrimEnd('/')
$curl = Get-Command curl.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $curl) { $curl = Get-Command curl -CommandType Application | Select-Object -First 1 }
$utf8 = [System.Text.UTF8Encoding]::new($false)
$OutputEncoding = [Console]::OutputEncoding = $utf8

function Invoke-Api {
    param(
        [string]$Method,
        [string]$Path,
        [int]$Expected,
        [object]$Body,
        [string]$Token
    )

    $curlArgs = @('--silent', '--show-error', '--max-time', '10', '--request', $Method,
        '--write-out', '\n%{http_code}', "$BaseUrl$Path")
    if ($Token) { $curlArgs += @('--header', "Authorization: Bearer $Token") }
    $requestFile = $null
    try {
        if ($null -ne $Body) {
            $requestFile = [System.IO.Path]::GetTempFileName()
            [System.IO.File]::WriteAllText($requestFile, ($Body | ConvertTo-Json -Compress), $utf8)
            $curlArgs += @('--header', 'Content-Type: application/json', '--data-binary', "@$requestFile")
        }
        $lines = @(& $curl.Source @curlArgs)
        if ($LASTEXITCODE -ne 0 -or $lines.Count -eq 0) { throw "curl failed for $Path" }
        $status = [int]$lines[-1]
        $json = ($lines | Select-Object -SkipLast 1) -join [System.Environment]::NewLine
        Write-Host "$Method $Path -> HTTP $status"
        if ($status -ne $Expected) { throw "Expected HTTP $Expected but received HTTP $status." }
        if ($json) {
            if ($Path -notlike '*/login') { Write-Host $json }
            return ,($json | ConvertFrom-Json)
        }
    }
    finally {
        if ($requestFile) { Remove-Item -LiteralPath $requestFile }
    }
}

function Wait-Api {
    for ($attempt = 0; $attempt -lt 30; $attempt++) {
        $healthy = $true
        foreach ($service in @('accounts', 'tags', 'notes')) {
            & $curl.Source --silent --fail --max-time 2 "$BaseUrl/api/v1/$service/health" | Out-Null
            if ($LASTEXITCODE -ne 0) { $healthy = $false }
        }
        if ($healthy) { return }
        Start-Sleep -Seconds 1
    }
    throw 'The three API health endpoints did not become ready.'
}

if ($EvidencePath) { Start-Transcript -Path $EvidencePath | Out-Null }
try {
    Wait-Api
    if (-not $ApiOnly) {
        docker compose ps | ForEach-Object { Write-Host $_ }
        if ($LASTEXITCODE -ne 0) { throw 'docker compose ps failed.' }
    }

    $sample = [guid]::NewGuid().ToString('N').Substring(0, 8)
    $credentials = @{ email = "notes-$sample@example.test"; password = "Demo-$sample-123" }
    $null = Invoke-Api -Method POST -Path '/api/v1/accounts/register' -Expected 201 -Body $credentials
    $login = Invoke-Api -Method POST -Path '/api/v1/accounts/login' -Expected 200 -Body $credentials
    if (-not $login.token) { throw 'The login response is missing a token.' }
    $token = $login.token

    $tag = Invoke-Api -Method POST -Path '/api/v1/tags' -Expected 201 -Token $token -Body @{ name = 'Study' }
    $draft = @{ title = 'Docker checklist'; body = 'Verify the volume.'; tagIds = @($tag.id) }
    $note = Invoke-Api -Method POST -Path '/api/v1/notes' -Expected 201 -Token $token -Body $draft
    $notePath = "/api/v1/notes/$($note.id)"
    $null = Invoke-Api -Method GET -Path $notePath -Expected 200 -Token $token
    $search = Invoke-Api -Method GET -Path "/api/v1/notes?q=volume&tagId=$($tag.id)" -Expected 200 -Token $token
    if (@($search).Count -ne 1 -or $search[0].id -ne $note.id) { throw 'Search did not return the note.' }
    Write-Host 'PASS: registration, login, tag assignment, note retrieval and search.'

    if ($ApiOnly) { return }
    $previousDatabase = docker compose ps --quiet db
    if ($LASTEXITCODE -ne 0 -or -not $previousDatabase) { throw 'Could not identify the database container.' }
    docker compose up -d --no-deps --force-recreate --wait db
    if ($LASTEXITCODE -ne 0) { throw 'Could not recreate the database container.' }
    $currentDatabase = docker compose ps --quiet db
    if ($LASTEXITCODE -ne 0 -or -not $currentDatabase -or $currentDatabase -eq $previousDatabase) {
        throw 'Expected a new database container ID.'
    }
    Write-Host "Database container recreated: $previousDatabase -> $currentDatabase"
    docker compose ps | ForEach-Object { Write-Host $_ }
    if ($LASTEXITCODE -ne 0) { throw 'docker compose ps failed after recreation.' }
    Wait-Api
    $persisted = Invoke-Api -Method GET -Path $notePath -Expected 200 -Token $token
    $detailsMatch = $persisted.id -eq $note.id -and $persisted.title -eq $draft.title -and $persisted.body -eq $draft.body
    $tagMatches = @($persisted.tagIds).Count -eq 1 -and $persisted.tagIds[0] -eq $tag.id
    if (-not ($detailsMatch -and $tagMatches)) { throw 'The note did not survive database container recreation.' }
    Write-Host 'PASS: note, tag assignment and session survived database container recreation.'
}
finally {
    if ($EvidencePath) { Stop-Transcript | Out-Null }
}
