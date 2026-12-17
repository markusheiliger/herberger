# Quickstart: Validate the Source Layout

Run these checks from the repository root in a fresh checkout.

## Prerequisites

- Git
- Windows PowerShell 5.1 or PowerShell 7+

## Check the exact directory hierarchy

```powershell
function Assert-DirectoryNames {
    param([string]$Path, [string[]]$Expected)

    $comparer = [System.StringComparer]::Ordinal
    $expectedSet = [System.Collections.Generic.HashSet[string]]::new($comparer)
    foreach ($name in $Expected) {
        [void]$expectedSet.Add($name)
    }

    $actual = @(Get-ChildItem -LiteralPath $Path -Directory -Force -ErrorAction Stop)
    $actualSet = [System.Collections.Generic.HashSet[string]]::new($comparer)
    foreach ($directory in $actual) {
        [void]$actualSet.Add($directory.Name)
    }

    if ($actual.Count -ne $Expected.Count -or -not $actualSet.SetEquals($expectedSet)) {
        throw "Directory mismatch at ${Path}: expected [$($Expected -join ', ')]; found [$($actual.Name -join ', ')]"
    }
}

Assert-DirectoryNames .\src @('client', 'platform', 'staff')
Assert-DirectoryNames .\src\staff @('containers', 'manager', 'sdk')
Assert-DirectoryNames .\src\staff\containers @('detector', 'render')
```

**Expected outcome**: All checks complete without throwing. `Get-ChildItem -Force` includes hidden immediate directories, and ordinal case-sensitive set equality plus a count check ensures each path contains exactly the required names and no extras. There is no dedicated Management Web UI folder; that source belongs under `src/platform`.

## Review the ownership guide and scope

Compare `docs/source-layout.md` with the constitution and the [Fundamental Architecture](../../docs/Herberger-Fundamental-Architecture.md). Confirm that the guide describes the responsibilities of all five constitutional components and four staff building blocks, assigns the Management Web UI source to `src/platform`, states that Platform serves it in production, and does not describe the UI as a separate production service.

Confirm the reference bundle is tracked and the Markdown image link resolves to its sibling diagram:

```powershell
$architectureFiles = @(
    'docs/Herberger-Fundamental-Architecture.md',
    'docs/Herberger-Fundamental-Architecture.svg'
)

foreach ($path in $architectureFiles) {
    git ls-files --error-unmatch -- $path
    if ($LASTEXITCODE -ne 0) {
        throw "Architecture reference is not tracked: $path"
    }
}

if (-not (Test-Path -LiteralPath .\docs\Herberger-Fundamental-Architecture.svg -PathType Leaf)) {
    throw 'The Markdown architecture reference target is missing.'
}
```

Run this check against the proposed tracked change (or its committed checkout), not merely against local files. Also confirm both paths appear in the final PR/commit file list; local existence alone does not ensure reviewers receive them in a fresh checkout.

Review the change list. It should contain the canonical architecture reference bundle, feature documentation, placeholders for exactly `client`, `platform`, and `staff` under `src` and the required Staff descendants, and the ownership guide; no runnable projects, dependencies, runtime contracts, access controls, initialization behavior, deployment changes, or support claims should be present.
