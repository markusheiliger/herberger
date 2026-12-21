# Quickstart: Validate the `src` Layout

Run these checks from the repository root after implementation. They verify the
[layout contract](contracts/layout.md); the README content rules are checked by review.

## Prerequisites

- A clean checkout of the branch with this feature implemented.
- PowerShell 7 (`pwsh`).

## 1. Exact folder set and README coverage (FR-001, FR-006, FR-009, FR-010, SC-001)

Extract the expected folder list from the contract's tree, then compare it with `src`:

```powershell
$tree = (Get-Content specs/20261221-190308-src-building-blocks/contracts/layout.md -Raw) -split '```text|```' | Select-Object -Index 1
$expected = @('src'); $stack = @()
foreach ($line in ($tree -split "`n" | Select-Object -Skip 1)) {
  if ($line -notmatch '^(?<indent>[│ ]*)[├└]── (?<name>[^/\s]+)/') { continue }
  $depth = $Matches.indent.Length / 4
  $stack = @($stack | Select-Object -First $depth) + $Matches.name
  $expected += 'src/' + ($stack -join '/')
}
$actual = @('src') + (Get-ChildItem src -Directory -Recurse | ForEach-Object { [IO.Path]::GetRelativePath((Get-Location).Path, $_.FullName) -replace '\\','/' })
Compare-Object ($expected | Sort-Object) ($actual | Sort-Object)   # Expected: no output
$expected | Where-Object { -not (Test-Path "$_/README.md") }        # Expected: no output
```

## 2. Placeholder-only scope (FR-012, SC-005)

```powershell
Get-ChildItem src -File -Recurse | Where-Object Name -ne 'README.md'   # Expected: no output
git status --porcelain -- . ':!src' ':!specs' ':!.specify' ':!.github' ':!extensions'   # Expected: README.md and .gitignore only (research R11)
```

## 3. Navigation (FR-011, SC-004)

1. Open the root `README.md` and follow its link to `src/README.md`.
2. From `src/README.md`, follow the links to `shared`, `platform`, `client` and `staff`.

Expected: every block README is reached in at most two links, and every relative link in
`src/**/README.md` resolves:

```powershell
Get-ChildItem src -Filter README.md -Recurse | ForEach-Object {
  $dir = $_.DirectoryName
  [regex]::Matches((Get-Content $_.FullName -Raw), '\]\((?!https?:)([^)#]+)') |
    Where-Object { -not (Test-Path (Join-Path $dir $_.Groups[1].Value)) } |
    ForEach-Object { "$($_.Groups[1].Value) in $dir" }
}   # Expected: no output
```

## 4. Boundary rules (FR-004, FR-004a, FR-008)

Check that these statements appear in the named READMEs:

| README | Statement |
|---|---|
| `src/README.md` | Blocks may depend on `src/shared`, never on each other; `src/shared` depends on nothing. |
| `src/platform/README.md` | The Management Web UI is served by the Platform in production and is not a separate service. |
| `src/platform/src/Herberger.Platform.AppHost/README.md` | Orchestrates only Platform resources; does not reference Staff or Client. |
| `src/staff/README.md` | Staff runs independently in local development. |
| `src/shared/README.md` | Contracts only. |

## 5. Usability checks (SC-002, SC-003)

- Give a contributor who has not seen the layout one example task for each area and ask them
  to name the folder. Target: at least 90% correct within 10 minutes.
- Ask a contributor to describe a new container named `example` using only
  `src/staff/containers/README.md`. Target: under 5 minutes and identical in shape to
  `detector` and `render`.
