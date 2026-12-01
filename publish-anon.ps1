[CmdletBinding()]
param(
    [string]$RemoteUrl,
    [string]$CreateRepo,
    [switch]$Private,
    [switch]$ForceLogin,
    [string]$Branch = "main",
    [string]$AnonName = $(if ($env:ANON_NAME) { $env:ANON_NAME } else { "Anonymous" }),
    [string]$AnonEmail = $(if ($env:ANON_EMAIL) { $env:ANON_EMAIL } else { "anon@users.noreply.github.com" }),
    [string]$AnonDate = $(if ($env:ANON_DATE) { $env:ANON_DATE } else { "2020-01-01T00:00:00Z" }),
    [string]$CommitMessage = $(if ($env:COMMIT_MSG) { $env:COMMIT_MSG } else { "Initial commit" })
)

$ErrorActionPreference = "Stop"

if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
    throw "Git is not installed or not in PATH."
}

function Ensure-GitHubAuth {
    param([switch]$Force)

    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
        return $false
    }

    if ($Force) {
        Write-Host "Starting GitHub login..." -ForegroundColor Yellow
        gh auth login --web
        if ($LASTEXITCODE -ne 0) {
            throw "GitHub login failed or was cancelled."
        }
        gh auth setup-git | Out-Null
        return $true
    }

    gh auth status *> $null
    if ($LASTEXITCODE -ne 0) {
        Write-Host "Not signed in to GitHub CLI. Launching login prompt..." -ForegroundColor Yellow
        gh auth login --web
        if ($LASTEXITCODE -ne 0) {
            throw "GitHub login failed or was cancelled."
        }
        gh auth setup-git | Out-Null
    }
    return $true
}

$srcDir = (Get-Location).Path
$tmpDir = Join-Path ([System.IO.Path]::GetTempPath()) ("git-anon-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $tmpDir | Out-Null

try {
    # Copy working tree while excluding .git, node_modules, and .env files
    $robocopyArgs = @(
        $srcDir,
        $tmpDir,
        "/E",
        "/NFL", "/NDL", "/NJH", "/NJS", "/NC", "/NS",
        "/XD", ".git", "node_modules", ".venv", "__pycache__",
        "/XF", ".env", ".env.*"
    )
    robocopy @robocopyArgs | Out-Null
    if ($LASTEXITCODE -gt 7) {
        throw "robocopy failed with exit code $LASTEXITCODE"
    }

    Push-Location $tmpDir
    try {
        git init -b $Branch | Out-Null
        git config user.name $AnonName
        git config user.email $AnonEmail
        git add -A

        $env:GIT_AUTHOR_NAME = $AnonName
        $env:GIT_AUTHOR_EMAIL = $AnonEmail
        $env:GIT_AUTHOR_DATE = $AnonDate
        $env:GIT_COMMITTER_NAME = $AnonName
        $env:GIT_COMMITTER_EMAIL = $AnonEmail
        $env:GIT_COMMITTER_DATE = $AnonDate

        git commit -m $CommitMessage | Out-Null

        if ($CreateRepo) {
            if (-not (Ensure-GitHubAuth -Force:$ForceLogin)) {
                throw "GitHub CLI (gh) is required for -CreateRepo. Install it from https://cli.github.com/"
            }
            $visibility = if ($Private) { "--private" } else { "--public" }
            gh repo create $CreateRepo $visibility --source=. --remote=origin --push
            if ($LASTEXITCODE -ne 0) {
                throw "Failed to create or push repository via gh."
            }
        }
        else {
            if (-not $RemoteUrl) {
                throw "Provide -RemoteUrl or -CreateRepo <owner/repo>."
            }

            # If gh is installed and URL is HTTPS, ensure auth & wire gh as credential helper
            if ($RemoteUrl -match "^https://github\.com/") {
                $null = Ensure-GitHubAuth -Force:$ForceLogin
            }

            git remote add origin $RemoteUrl
            $env:GIT_TERMINAL_PROMPT = "1"
            git push -u origin $Branch --force
            if ($LASTEXITCODE -ne 0) {
                throw "git push failed."
            }
        }

        Write-Host "Pushed anonymized snapshot to GitHub." -ForegroundColor Green
    }
    finally {
        Pop-Location
        Remove-Item -LiteralPath "Env:GIT_AUTHOR_NAME" -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath "Env:GIT_AUTHOR_EMAIL" -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath "Env:GIT_AUTHOR_DATE" -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath "Env:GIT_COMMITTER_NAME" -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath "Env:GIT_COMMITTER_EMAIL" -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath "Env:GIT_COMMITTER_DATE" -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath "Env:GIT_TERMINAL_PROMPT" -ErrorAction SilentlyContinue
    }
}
finally {
    if (Test-Path -LiteralPath $tmpDir) {
        Remove-Item -Recurse -Force -LiteralPath $tmpDir
    }
}