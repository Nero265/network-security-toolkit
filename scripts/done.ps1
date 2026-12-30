# Posle spojenog PR-a: prelazi na main, povlaci izmene i brise lokalnu granu.

$branch = git branch --show-current
if (-not $branch -or $branch -eq "main") { Write-Host "Nisi na feature grani."; exit 1 }

if (git status --porcelain --untracked-files=no) { Write-Host "Imas nekomitovane izmene."; exit 1 }

$answer = Read-Host "Da li je PR za '$branch' spojen? (y/n)"
if ($answer -ne "y") { exit }

git switch main
if ($LASTEXITCODE -ne 0) { exit 1 }

git pull --ff-only
if ($LASTEXITCODE -ne 0) { exit 1 }

git branch -D $branch