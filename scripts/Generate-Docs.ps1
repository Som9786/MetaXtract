<#
.SYNOPSIS
    Generates the AI documentation (data\{database}\catalog) from the MetaXtract export
    (data\{database}\extracted) with an AI coding agent installed on this machine, then checks the result.
.DESCRIPTION
    Shows the supported agents that are installed (arrow keys + Enter), runs the chosen one without
    interaction on prompt.md (with the instruction files in instructions\), and validates data\{database}\catalog:
    expected files, JSON format, coverage of every table and column, headings from the instruction files, consistency, links and
    privacy. Fails if the agent changed anything outside that catalog folder or changed the export.
    Writes data\{database}\generate-docs-status.json (running, then passed, failed or stopped) for the MetaXtract page.

    Each database has its own folder under data\. With one database there, it is used; with several,
    choose one with -Database (the MetaXtract page shows the full command).

    Works from scripts\ in the repository and in a published package (prompt.md is one folder up).
    The export and prompt are sent to the chosen agent's provider.

    Claude Code (tested) may only read the prompt, instructions\, data\{database}\extracted and data\{database}\catalog, and
    only write data\{database}\catalog. The other agents are untested here and run with broader rights (Codex:
    the whole folder, including appsettings.json); they need -AllowUntested.
.EXAMPLE
    .\Generate-Docs.ps1
.EXAMPLE
    .\Generate-Docs.ps1 -Database SEH_Intelligence_Demo -Agent claude
.EXAMPLE
    .\Generate-Docs.ps1 -List
#>
[CmdletBinding()]
param(
    # Skip the menu and use this agent command (for example claude or codex).
    [string]$Agent,
    # The database folder under data\ (data\<Database>\extracted). Needed when several databases have a snapshot.
    [string]$Database,
    # Only list the agents found on this machine.
    [switch]$List,
    # Only validate the existing data\{database}\catalog.
    [switch]$CheckOnly,
    # Do not ask for confirmation before sending the export to the agent.
    [switch]$Yes,
    # Allow agents not tested with this script (codex, gemini, qwen, copilot, cursor-agent, opencode).
    # They run with broader rights than Claude Code here (for example the whole folder, including appsettings.json).
    [switch]$AllowUntested,
    [switch]$NoPause
)

$ErrorActionPreference = 'Stop'

# ---- Locations: the folder with prompt.md (one up from scripts\ in the repository and the package) ----
$root = @($PSScriptRoot, (Split-Path $PSScriptRoot -Parent)) |
    Where-Object { Test-Path (Join-Path $_ 'prompt.md') } | Select-Object -First 1
# Set by Select-Database: data\{database}\extracted (input) and data\{database}\catalog (output).
$dbFolder = $null
$extracted = $null
$catalog = $null
$catalogLabel = 'data\{database}\catalog'
# The instruction files the prompt refers to (instructions\README.md explains them).
$instructionsDir = if ($root) { Join-Path $root 'instructions' } else { $null }
$stateFile = Join-Path $env:LOCALAPPDATA 'MetaXtract\generate-docs.json'

# The instruction given to every agent, for one database folder. No double quotes: it is passed on stdin
# or as one argument. DEPLOYMENT.md shows it for running the prompt by hand; keep it in sync.
function Get-Instruction([string]$folder) {
    $in = "data/$folder/extracted/"
    $out = "data/$folder/catalog/"
    @"
Follow prompt.md in the current folder exactly and completely.
In the prompt, {database} is ${folder}: the input folder is $in and the output folder is $out.
Read the prompt, the instruction files in instructions/ and the files in $in only; do not use any other knowledge or files.
Write the output only to $out (create it if needed; replace files from an earlier run).
Do not create, change or delete any file outside $out, and never change $in.
Do not ask questions; there is nobody to answer. Finish with a short summary of what you wrote.
"@
}

# The database folder: -Database, or the only folder under data\ that has a snapshot.
function Select-Database {
    $dataDir = Join-Path $root 'data'
    $available = @(Get-ChildItem $dataDir -Directory -ErrorAction SilentlyContinue |
        Where-Object { Test-Path (Join-Path $_.FullName 'extracted\database.json') } | ForEach-Object Name)
    $folder = $Database
    if (-not $folder) {
        if ($available.Count -eq 0) { throw 'No snapshot was found in data\{database}\extracted. Generate a snapshot in MetaXtract first.' }
        if ($available.Count -gt 1) { throw "Several databases have a snapshot: $($available -join ', '). Choose one with -Database <name>." }
        $folder = $available[0]
    } elseif ($available -notcontains $folder) {
        $list = if ($available.Count) { " Snapshots found: $($available -join ', ')." } else { '' }
        throw "data\$folder\extracted\database.json was not found. Generate a snapshot in MetaXtract first.$list"
    }
    $script:dbFolder = $folder
    $script:extracted = Join-Path $dataDir "$folder\extracted"
    $script:catalog = Join-Path $dataDir "$folder\catalog"
    $script:catalogLabel = "data\$folder\catalog"
    $script:instruction = Get-Instruction $folder
}

# ---- Supported agents: how to run each one without interaction ----
# Tested = verified with this script. Others follow the agent's documented non-interactive mode.
$agents = @(
    [pscustomobject]@{ Command = 'claude'; Name = 'Claude Code'; Tested = $true; Stdin = $true; Args = {
        # Each rule is a separate argument, so a database folder name with spaces stays one rule.
        # dontAsk denies everything not allowed here. Read(path) rules also apply to Glob and Grep;
        # Edit(path) rules cover every file-writing tool, so nothing outside the catalog can be written.
        @('-p', '--permission-mode', 'dontAsk', '--no-session-persistence',
          '--allowedTools',
            'Read(./prompt.md)',
            'Read(./instructions/**)',
            "Read(./data/$dbFolder/extracted/**)",
            "Read(./data/$dbFolder/catalog/**)",
            'Glob', 'Grep',
            "Edit(./data/$dbFolder/catalog/**)",
          '--disallowedTools',
            'Bash', 'PowerShell', 'WebFetch', 'WebSearch',
            # Secrets and repository internals stay unreadable even through Glob/Grep (deny wins over allow).
            'Read(**/appsettings*.json)', 'Read(./.git/**)', 'Read(./.claude/**)', 'Read(./src/**)', 'Read(./tests/**)'
            # Other databases' exports and catalogs.
            @(Get-ChildItem (Join-Path $root 'data') -Directory -ErrorAction SilentlyContinue |
                Where-Object Name -ne $dbFolder | ForEach-Object { "Read(./data/$($_.Name)/**)" })) } }
    [pscustomobject]@{ Command = 'codex'; Name = 'Codex CLI'; Tested = $false; Stdin = $true; Args = {
        @('exec', '--sandbox', 'workspace-write', '--skip-git-repo-check', '--ephemeral', '--color', 'never', '-') } }
    [pscustomobject]@{ Command = 'gemini'; Name = 'Gemini CLI'; Tested = $false; Stdin = $false; Args = {
        @('--approval-mode', 'auto_edit', '-p', $instruction) } }
    [pscustomobject]@{ Command = 'qwen'; Name = 'Qwen Code'; Tested = $false; Stdin = $false; Args = {
        @('--approval-mode', 'auto_edit', '-p', $instruction) } }
    [pscustomobject]@{ Command = 'copilot'; Name = 'GitHub Copilot CLI'; Tested = $false; Stdin = $false; Args = {
        @('-p', $instruction, '--allow-all-tools') } }
    [pscustomobject]@{ Command = 'cursor-agent'; Name = 'Cursor'; Tested = $false; Stdin = $false; Args = {
        @('-p', $instruction, '--force') } }
    [pscustomobject]@{ Command = 'opencode'; Name = 'OpenCode'; Tested = $false; Stdin = $false; Args = {
        @('run', $instruction) } }
)
# Known agents without a supported non-interactive setup here: listed as "installed, not supported".
$otherAgents = [ordered]@{
    'agy' = 'Antigravity'; 'alquimia' = 'Alquimia AI'; 'amp' = 'Amp'; 'auggie' = 'Auggie CLI'; 'bob' = 'IBM Bob'
    'cline' = 'Cline'; 'codebuddy' = 'CodeBuddy'; 'command-code' = 'Command Code'; 'devin' = 'Devin for Terminal'
    'droid' = 'Factory Droid'; 'firebender' = 'Firebender'; 'forge' = 'Forge'; 'goose' = 'Goose'; 'grok' = 'Grok Build'
    'hermes' = 'Hermes Agent'; 'junie' = 'Junie'; 'kilocode' = 'Kilo Code'; 'kimi' = 'Kimi Code'; 'kiro-cli' = 'Kiro CLI'
    'lingma' = 'Lingma'; 'omp' = 'Oh My Pi'; 'aider' = 'Aider'
}

function Find-Agents {
    $found = foreach ($a in $agents) {
        $cmd = Get-Command $a.Command -CommandType Application, ExternalScript -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($cmd) { $a | Add-Member -NotePropertyName Path -NotePropertyValue $cmd.Source -PassThru -Force }
    }
    $other = foreach ($k in $otherAgents.Keys) {
        if (Get-Command $k -CommandType Application, ExternalScript -ErrorAction SilentlyContinue) {
            [pscustomobject]@{ Command = $k; Name = $otherAgents[$k] }
        }
    }
    @{ Supported = @($found); Unsupported = @($other) }
}

function Read-State {
    try { if (Test-Path $stateFile) { return Get-Content $stateFile -Raw | ConvertFrom-Json } } catch { }
    [pscustomobject]@{ lastAgent = $null }
}

function Save-State([string]$agentCommand) {
    try {
        New-Item -ItemType Directory -Path (Split-Path $stateFile) -Force | Out-Null
        @{ lastAgent = $agentCommand } | ConvertTo-Json | Set-Content $stateFile -Encoding UTF8
    } catch { }
}

function Show-Menu($items, $unsupported, [int]$selected) {
    $label = { param($i) "{0}  ({1}){2}" -f $i.Command, $i.Name, $(if ($i.Tested) { '' } elseif ($AllowUntested) { '  - untested' } else { '  - untested, needs -AllowUntested' }) }
    $interactive = -not [Console]::IsInputRedirected -and -not [Console]::IsOutputRedirected
    Write-Host ''
    Write-Host '  Choose the AI agent to generate the documentation:' -ForegroundColor Cyan
    Write-Host ''
    if (-not $interactive) {
        for ($i = 0; $i -lt $items.Count; $i++) { Write-Host ("  {0}. {1}" -f ($i + 1), (& $label $items[$i])) }
        foreach ($u in $unsupported) { Write-Host ("     {0}  ({1})  - installed, not supported" -f $u.Command, $u.Name) -ForegroundColor DarkGray }
        $answer = Read-Host "  Number (Enter = $($selected + 1))"
        if ([string]::IsNullOrWhiteSpace($answer)) { return $items[$selected] }
        $n = 0
        if ([int]::TryParse($answer, [ref]$n) -and $n -ge 1 -and $n -le $items.Count) { return $items[$n - 1] }
        return $null
    }

    # Reserve the lines first so the menu can be redrawn in place even when the console scrolls.
    $lines = $items.Count + $unsupported.Count + 2
    1..$lines | ForEach-Object { Write-Host '' }
    $top = [Math]::Max(0, [Console]::CursorTop - $lines)
    $draw = {
        [Console]::SetCursorPosition(0, $top)
        for ($i = 0; $i -lt $items.Count; $i++) {
            $text = & $label $items[$i]
            if ($i -eq $selected) { Write-Host ("  > " + $text).PadRight(70) -ForegroundColor Cyan }
            else { Write-Host ("    " + $text).PadRight(70) }
        }
        foreach ($u in $unsupported) { Write-Host ("    {0}  ({1})  - installed, not supported" -f $u.Command, $u.Name).PadRight(70) -ForegroundColor DarkGray }
        Write-Host ''
        Write-Host '  Up/Down to move, Enter to start, Esc to cancel'.PadRight(70) -ForegroundColor DarkGray
    }
    & $draw
    while ($true) {
        $key = [Console]::ReadKey($true)
        switch ($key.Key) {
            'UpArrow' { $selected = ($selected - 1 + $items.Count) % $items.Count; & $draw }
            'DownArrow' { $selected = ($selected + 1) % $items.Count; & $draw }
            'Enter' { return $items[$selected] }
            'Escape' { return $null }
        }
    }
}

# ---- Snapshots to prove what changed ----
function Get-Snapshot {
    # The chosen database's catalog is the agent's output; everything else must stay unchanged.
    # Build output and package folders are skipped for speed. .claude is included; from .git (too big to scan
    # whole) the parts an agent could abuse are included: hooks, info, config and the other top-level files.
    $skipDirs = '\\(\.git|node_modules|bin|obj|publish|wwwroot|\.vs|' + [regex]::Escape("data\$dbFolder\catalog") + ')(\\|$)'
    $files = @(Get-ChildItem $root -Recurse -File -Force -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName.Substring($root.Length) -notmatch $skipDirs -and $_.Name -notlike '*.log' -and $_.Name -notlike 'generate-docs-*.txt' })
    $git = Join-Path $root '.git'
    if (Test-Path $git -PathType Container) {
        # index, FETCH_HEAD and ORIG_HEAD change with ordinary git use (for example an editor refreshing status).
        $files += @(Get-ChildItem $git -File -Force -ErrorAction SilentlyContinue | Where-Object { $_.Name -notin 'index', 'FETCH_HEAD', 'ORIG_HEAD' })
        $files += @(Get-ChildItem (Join-Path $git 'hooks'), (Join-Path $git 'info') -Recurse -File -Force -ErrorAction SilentlyContinue)
    }
    $map = @{}
    foreach ($f in $files) { $map[$f.FullName.Substring($root.Length + 1)] = "$($f.Length)|$($f.LastWriteTimeUtc.Ticks)" }
    $map
}
function Compare-Snapshot($before, $after) {
    $changed = @()
    foreach ($k in $after.Keys) { if (-not $before.ContainsKey($k)) { $changed += "added: $k" } elseif ($before[$k] -ne $after[$k]) { $changed += "changed: $k" } }
    foreach ($k in $before.Keys) { if (-not $after.ContainsKey($k)) { $changed += "deleted: $k" } }
    $changed | Sort-Object
}
function Get-InputHashes {
    $h = @{}
    Get-ChildItem $extracted -File | ForEach-Object { $h[$_.Name] = (Get-FileHash $_.FullName -Algorithm SHA256).Hash }
    $h
}

# ---- Validation of data\{database}\catalog (the prompt's completion checks) ----
function Test-Catalog {
    $problems = New-Object System.Collections.Generic.List[string]
    $ok = { param($cond, $msg) if (-not $cond) { $problems.Add($msg) } }
    $read = { param($p) Get-Content $p -Raw -Encoding UTF8 | ConvertFrom-Json }
    $props = { param($o) ($o.PSObject.Properties.Name | Sort-Object) -join ',' }

    if (-not (Test-Path $catalog)) { return @("$catalogLabel does not exist") }
    $src = & $read (Join-Path $extracted 'database.json')
    $srcTables = [ordered]@{}
    foreach ($t in $src.tables) { $srcTables[$t.fullName] = & $read (Join-Path $extracted $t.files.schema) }
    $ids = @($srcTables.Keys)
    $nameOf = {
        param($id)
        $table = $id.Substring($id.IndexOf('.') + 1)
        $clash = @($ids | Where-Object { $_.Substring($_.IndexOf('.') + 1) -ieq $table }).Count -gt 1
        $(if ($clash) { $id } else { $table }).ToLowerInvariant()
    }

    # Exact file list
    $expected = @('database.json', 'relationships.json', 'business-areas.json', 'database-overview.md', 'relationships.md', 'business-areas.md') +
        @($ids | ForEach-Object { "tables/$(& $nameOf $_).json" }) + @($ids | ForEach-Object { "documentation/$(& $nameOf $_).md" })
    $actual = @(Get-ChildItem $catalog -Recurse -File | ForEach-Object { $_.FullName.Substring($catalog.Length + 1).Replace('\', '/') })
    foreach ($f in $actual) { & $ok ($expected -contains $f) "unexpected file: $f" }
    foreach ($f in $expected) { & $ok ($actual -contains $f) "missing file: $f" }

    # JSON parses
    $json = @{}
    foreach ($f in $actual | Where-Object { $_ -like '*.json' }) {
        try { $json[$f] = & $read (Join-Path $catalog $f) } catch { $problems.Add("invalid JSON: $f") }
    }
    $db = $json['database.json']; $areas = $json['business-areas.json']; $rels = $json['relationships.json']
    if ($db -and $areas -and $rels) {
        & $ok ((& $props $db) -eq 'counts,database,documents,tables') 'database.json: properties'
        & $ok ((& $props $areas) -eq 'businessAreas') 'business-areas.json: properties'
        & $ok ((& $props $rels) -eq 'relationships') 'relationships.json: properties'
        $s = $src.summary
        $expectCounts = @{ schemas = $s.schemaCount; tables = $s.tableCount; columns = $s.columnCount; rows = $s.totalRows; relationships = $s.relationshipCount
            indexes = $s.indexCount; views = $s.viewCount; procedures = $s.procedureCount; functions = $s.functionCount; triggers = $s.triggerCount }
        foreach ($k in $expectCounts.Keys) { & $ok ($db.counts.$k -eq $expectCounts[$k]) "database.json: count $k" }
        & $ok ((@($db.tables | ForEach-Object id) -join ',') -eq ($ids -join ',')) 'database.json: tables do not match the export'
        # Every foreign key of the export once as "confirmed"; "inferred" relationships come on top.
        $confirmed = @($rels.relationships | Where-Object { $_.evidence -eq 'confirmed' })
        & $ok ($confirmed.Count -eq @($src.relationships).Count) "relationships.json: $($confirmed.Count) confirmed relationship(s), but the export has $(@($src.relationships).Count) foreign key(s)"
        foreach ($sr in $src.relationships) {
            & $ok (@($confirmed | Where-Object { $_.from.table -eq $sr.from.fullName -and $_.to.table -eq $sr.to.fullName }).Count -ge 1) "relationships.json: foreign key $($sr.name) ($($sr.from.fullName) -> $($sr.to.fullName)) missing"
        }
        # Tables outside this snapshot (a snapshot of selected tables) that a foreign key of the export points to or from.
        $outside = @($src.relationships | ForEach-Object { $_.from.fullName; $_.to.fullName } | Where-Object { $ids -notcontains $_ } | Sort-Object -Unique)
        foreach ($d in $db.documents) {
            & $ok ((& $props $d) -eq 'id,path,table,title') "document $($d.id): properties"
            & $ok (Test-Path (Join-Path $catalog $d.path)) "document path missing: $($d.path)"
        }
        foreach ($t in $db.tables) {
            & $ok ((& $props $t) -eq 'businessArea,columnCount,detailsPath,id,name,primaryKey,purpose,relatedTables,rowCount,rowCountExact,schema') "table $($t.id): properties"
            & $ok ($t.detailsPath -eq "tables/$(& $nameOf $t.id).json") "table $($t.id): detailsPath"
            $st = $srcTables[$t.id]
            if (-not $st) { continue }
            & $ok ($t.rowCount -eq $st.table.rowCount -and $t.columnCount -eq @($st.columns).Count) "table $($t.id): counts"
            $inAreas = @($areas.businessAreas | Where-Object { $_.tables -contains $t.id })
            & $ok ($inAreas.Count -eq 1 -and $inAreas[0].name -eq $t.businessArea) "table $($t.id): business area"
            & $ok (@($db.documents | Where-Object { $_.table -eq $t.id -and $_.path -eq "documentation/$(& $nameOf $t.id).md" }).Count -eq 1) "table $($t.id): document entry"
            $detail = $json[$t.detailsPath]
            if (-not $detail) { continue }
            & $ok ($detail.id -eq $t.id -and $detail.businessArea -eq $t.businessArea) "$($t.detailsPath): id or business area"
            & $ok ((@($detail.columns | ForEach-Object name) -join ',') -eq (@($st.columns | ForEach-Object name) -join ',')) "$($t.detailsPath): columns"
            foreach ($c in $detail.columns) {
                $sc = $st.columns | Where-Object { $_.name -eq $c.name } | Select-Object -First 1
                if (-not $sc) { continue }
                $def = if ($sc.default) { $sc.default.definition } else { $null }
                & $ok ($c.dataType -eq $sc.fullDataType -and $c.nullable -eq $sc.isNullable -and $c.primaryKey -eq $sc.isPrimaryKey -and $c.default -eq $def) "$($t.detailsPath): column $($c.name) facts"
            }
        }
        foreach ($r in $rels.relationships) {
            $label = if ($r.name) { $r.name } else { "$($r.from.table) -> $($r.to.table)" }
            $fromT = $db.tables | Where-Object { $_.id -eq $r.from.table } | Select-Object -First 1
            $toT = $db.tables | Where-Object { $_.id -eq $r.to.table } | Select-Object -First 1
            # A side outside the snapshot is allowed only for a confirmed foreign key of the export; only the other side is checked.
            $unknown = @(@(@($r.from.table, $fromT), @($r.to.table, $toT)) | Where-Object { -not $_[1] -and -not ($r.evidence -eq 'confirmed' -and $outside -contains $_[0]) } | ForEach-Object { $_[0] })
            if ($unknown.Count) { $problems.Add("relationship ${label}: unknown table $($unknown -join ', ')"); continue }
            if ($fromT -and $toT) { & $ok ($fromT.relatedTables -contains $r.to.table -and $toT.relatedTables -contains $r.from.table) "relationship ${label}: relatedTables" }
            $fd = if ($fromT) { $json[$fromT.detailsPath] }; $td = if ($toT) { $json[$toT.detailsPath] }
            if ($fd) { & $ok (@($fd.relationships | Where-Object { $_.direction -eq 'outgoing' -and $_.relatedTable -eq $r.to.table }).Count -ge 1) "relationship ${label}: missing in $($fromT.detailsPath)" }
            if ($td) { & $ok (@($td.relationships | Where-Object { $_.direction -eq 'incoming' -and $_.relatedTable -eq $r.from.table }).Count -ge 1) "relationship ${label}: missing in $($toT.detailsPath)" }
        }
    }

    # Privacy and excluded content, links, code fences, column coverage in the Markdown
    $maskTokens = @()
    # Real values of sensitive columns in unsanitized data files (action notMasked): value -> "table.column".
    # Values shorter than 4 characters are skipped; they would match ordinary text.
    $unmasked = @{}
    foreach ($id in $ids) {
        $data = Join-Path $extracted $srcTables[$id].meta.relatedFiles.data
        if (Test-Path $data) {
            $dataDoc = & $read $data
            $notMasked = @($dataDoc.sanitization.columns | Where-Object { $_.action -eq 'notMasked' } | ForEach-Object { $_.column })
            foreach ($row in $dataDoc.rows) {
                foreach ($p in $row.PSObject.Properties) {
                    if ($p.Value -is [string] -and $p.Value -match '\[MASKED:[^:]+:([0-9a-f]+)\]') { $maskTokens += $Matches[1] }
                    if ($notMasked -contains $p.Name -and $null -ne $p.Value) {
                        $v = "$($p.Value)".Trim()
                        if ($v.Length -ge 4 -and -not $unmasked.ContainsKey($v)) { $unmasked[$v] = "$id.$($p.Name)" }
                    }
                }
            }
        }
    }
    foreach ($f in $actual) {
        $path = Join-Path $catalog $f
        $text = Get-Content $path -Raw -Encoding UTF8
        if ($null -eq $text) { $text = '' }  # empty file
        if ($src.database.server) { & $ok (-not $text.Contains($src.database.server)) "${f}: contains the server name" }
        # The documentation must not name the export tool (prompt.md).
        if ($src.meta.generator.name) { & $ok ($text.IndexOf($src.meta.generator.name, [StringComparison]::OrdinalIgnoreCase) -lt 0) "${f}: names the export tool '$($src.meta.generator.name)'" }
        foreach ($tok in $maskTokens) { & $ok (-not $text.Contains($tok)) "${f}: contains a masking token" }
        # The message names the column, never the value, so the check output does not repeat it.
        foreach ($v in $unmasked.Keys) { & $ok (-not $text.Contains($v)) "${f}: contains an unmasked sensitive value from $($unmasked[$v])" }
        if ($f -like '*.json') {
            foreach ($m in [regex]::Matches($text, '"evidence":\s*"([^"]*)"')) { & $ok (@('confirmed', 'inferred') -contains $m.Groups[1].Value) "${f}: evidence value $($m.Groups[1].Value)" }
            foreach ($banned in @($src.meta.generationRunId, 'aiGuidance', 'provenance', '.data.json')) { & $ok (-not $text.Contains($banned)) "${f}: contains excluded content '$banned'" }
        } else {
            & $ok (([regex]::Matches($text, '(?m)^```')).Count % 2 -eq 0) "${f}: unbalanced code fences"
            # Links inside code are not links: skip fenced blocks and `inline code` (SQL such as [decimal](12,2)).
            $prose = [regex]::Replace($text, '(?ms)^```.*?^```', '')
            $prose = [regex]::Replace($prose, '(`+)[^`]*?\1', '')
            foreach ($m in [regex]::Matches($prose, '\]\(([^)#\s]+)(#[^)]*)?\)')) {
                $target = $m.Groups[1].Value
                if ($target -match '^[a-z]+:') { continue }
                & $ok (Test-Path (Join-Path (Split-Path $path) $target)) "${f}: broken link $target"
            }
        }
    }
    foreach ($id in $ids) {
        $md = Join-Path $catalog "documentation\$(& $nameOf $id).md"
        if (Test-Path $md) {
            $text = Get-Content $md -Raw -Encoding UTF8
            if ($null -eq $text) { $text = '' }
            foreach ($c in $srcTables[$id].columns) { & $ok ($text.Contains('`' + $c.name + '`')) "documentation/$(& $nameOf $id).md: column $($c.name) not documented" }
        }
    }

    # Instruction files: each document has every heading of its instruction file (except headings with a {{placeholder}}
    # or marked <!-- optional -->) and none of the instruction file's AI/EDIT/optional comments.
    $headingsByFile = @{}
    foreach ($t in 'database-overview.md', 'relationships.md', 'business-areas.md', 'table.md') {
        $fence = $false
        $headingsByFile[$t] = @(Get-Content (Join-Path $instructionsDir $t) -Encoding UTF8 | ForEach-Object {
            if ($_ -match '^```') { $fence = -not $fence }
            elseif (-not $fence -and $_ -match '^#{1,6} ' -and $_ -notmatch '\{\{|<!--\s*optional\s*-->') { $_.Trim() }
        })
    }
    foreach ($f in $actual | Where-Object { $_ -like '*.md' }) {
        $source = if ($f -like 'documentation/*') { 'table.md' } else { $f }
        $text = Get-Content (Join-Path $catalog $f) -Raw -Encoding UTF8
        if ($null -eq $text) { $text = '' }
        & $ok ($text -notmatch '<!--\s*(AI:|EDIT:|optional\s*-->)') "${f}: an instruction comment (AI, EDIT or optional) was left in"
        foreach ($h in $headingsByFile[$source]) {
            & $ok ($text -match ('(?m)^' + [regex]::Escape($h) + '[ \t]*\r?$')) "${f}: heading '$h' from instructions/$source is missing"
        }
    }
    $problems.ToArray()
}

function Write-Problems($problems) {
    foreach ($p in $problems) { Write-Host "  - $p" -ForegroundColor Yellow }
}

# Run status for the MetaXtract page, in data\{database}\generate-docs-status.json (next to the catalog, so it is
# not part of the agent's output): "running" while the agent works, then "passed", "failed" or "stopped".
# pid lets the page see that a "running" window was closed.
$script:run = $null
function Write-RunStatus([string]$status, $problems = $null, [string]$agent = $null) {
    $now = [DateTime]::UtcNow.ToString('o')
    if ($status -eq 'running' -or -not $script:run) {
        $script:run = [ordered]@{ status = $status; startedUtc = $now; finishedUtc = $null; problems = $null; agent = $(if ($agent) { $agent } else { $null }); checkOnly = [bool]$CheckOnly; pid = $PID }
    }
    $script:run.status = $status
    if ($status -ne 'running') { $script:run.finishedUtc = $now; $script:run.problems = $problems }
    try {
        $file = Join-Path (Split-Path $catalog -Parent) 'generate-docs-status.json'
        [IO.File]::WriteAllText($file, ($script:run | ConvertTo-Json), (New-Object Text.UTF8Encoding $false))
    } catch {
        Write-Host "  [WARN] Could not write the run status for the MetaXtract page: $($_.Exception.Message)" -ForegroundColor Yellow
    }
}

# ---- Main ----
# Returns the exit code: 0 = success (or listing), 1 = failure or problems found, 2 = cancelled.
function Invoke-Main {
    if (-not $root) { throw 'prompt.md was not found next to this script or one folder up.' }

    $agentsFound = Find-Agents
    $found = $agentsFound.Supported
    $unsupported = $agentsFound.Unsupported

    if ($List) {
        Write-Host ''
        if ($found.Count -eq 0) { Write-Host '  No supported AI agent is installed.' -ForegroundColor Yellow }
        foreach ($a in $found) { Write-Host ("  {0,-13} {1,-20} {2,-9} {3}" -f $a.Command, $a.Name, $(if ($a.Tested) { 'tested' } else { 'untested' }), $a.Path) }
        foreach ($u in $unsupported) { Write-Host ("  {0,-13} {1,-20} installed, not supported" -f $u.Command, $u.Name) -ForegroundColor DarkGray }
        return 0
    }

    $missing = @('common.md', 'json-files.md', 'database-overview.md', 'relationships.md', 'business-areas.md', 'table.md') | Where-Object { -not (Test-Path (Join-Path $instructionsDir $_)) }
    if ($missing) { throw "instructions\$($missing -join ', instructions\') was not found next to prompt.md." }

    Select-Database

    if ($CheckOnly) {
        $problems = @(Test-Catalog)
        Write-RunStatus $(if ($problems.Count) { 'failed' } else { 'passed' }) $problems.Count
        if ($problems.Count -eq 0) { Write-Host "  $catalogLabel passed all checks." -ForegroundColor Green; return 0 }
        Write-Host "  $catalogLabel has $($problems.Count) problem(s):" -ForegroundColor Red
        Write-Problems $problems
        return 1
    }

    if ($found.Count -eq 0) {
        Write-Host ''
        Write-Host '  No supported AI agent is installed on this machine.' -ForegroundColor Yellow
        foreach ($u in $unsupported) { Write-Host ("  Found {0} ({1}), but it has no supported unattended mode here." -f $u.Command, $u.Name) -ForegroundColor DarkGray }
        Write-Host '  Install and sign in to one of: claude, codex, gemini, qwen, copilot, cursor-agent, opencode.'
        Write-Host '  Or open your AI tool in this folder and ask it to follow prompt.md.'
        return 1
    }

    if ($Agent) {
        $chosen = $found | Where-Object { $_.Command -eq $Agent } | Select-Object -First 1
        if (-not $chosen) { throw "Agent '$Agent' is not installed or not supported. Run with -List to see what is available." }
    } else {
        $last = (Read-State).lastAgent
        $start = [Math]::Max(0, [array]::IndexOf(@($found | ForEach-Object Command), $last))
        $chosen = Show-Menu $found $unsupported $start
        if (-not $chosen) { Write-Host '  Cancelled.'; return 2 }
    }
    if (-not $chosen.Tested -and -not $AllowUntested) {
        throw ("{0} ({1}) is untested with this script and runs with broad rights (it can read or change files outside " +
            "the catalog, such as appsettings.json). Use Claude Code, or run again with -AllowUntested to accept that.") -f $chosen.Command, $chosen.Name
    }
    Save-State $chosen.Command

    $db = Get-Content (Join-Path $extracted 'database.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    Write-Host ''
    Write-Host ("  Agent:    {0} ({1}){2}" -f $chosen.Command, $chosen.Name, $(if ($chosen.Tested) { '' } else { ' - untested with this script' }))
    Write-Host ("  Database: {0} ({1} tables), export {2}" -f $db.database.name, @($db.tables).Count, $db.meta.generatedAtUtc)
    Write-Host  "  Output:   $catalogLabel (replaced)"
    Write-Host  '  The export (structure and sanitized samples) and the prompt are sent to the agent''s provider.' -ForegroundColor Yellow
    if ($Yes) {
        Write-Host '  [WARN] -Yes: not asking for confirmation; sample rows from the export are sent to the AI provider now.' -ForegroundColor Yellow
    } else {
        $go = Read-Host '  Continue? (Y/n)'
        if ($go -and $go -notmatch '^(y|yes)$') { Write-Host '  Cancelled.'; return 2 }
    }

    $log = Join-Path $root ("generate-docs-{0:yyyyMMdd-HHmmss}.log" -f (Get-Date))
    # Before the snapshot of the folder, so this file does not count as changed by the agent.
    Write-RunStatus 'running' -agent $chosen.Command
    $inputBefore = Get-InputHashes
    $snapshotBefore = Get-Snapshot

    $agentArgs = @(& $chosen.Args)
    Write-Host ''
    Write-Host "  Running $($chosen.Command)... this can take several minutes. Log: $(Split-Path $log -Leaf)" -ForegroundColor Cyan
    $started = Get-Date
    Push-Location $root
    # Agents write progress to stderr; with 'Stop' PowerShell would turn that into a terminating error.
    $ErrorActionPreference = 'Continue'
    try {
        # Agent output goes to the console and the log only, never into this function's result.
        if ($chosen.Stdin) { $instruction | & $chosen.Path @agentArgs 2>&1 | ForEach-Object { if ($_ -is [System.Management.Automation.ErrorRecord]) { $_.Exception.Message } else { "$_" } } | Tee-Object -FilePath $log | ForEach-Object { Write-Host "  | $_" } }
        else { & $chosen.Path @agentArgs 2>&1 | ForEach-Object { if ($_ -is [System.Management.Automation.ErrorRecord]) { $_.Exception.Message } else { "$_" } } | Tee-Object -FilePath $log | ForEach-Object { Write-Host "  | $_" } }
        $agentExit = $LASTEXITCODE
    } finally {
        Pop-Location
        $ErrorActionPreference = 'Stop'
    }
    $minutes = [Math]::Round(((Get-Date) - $started).TotalMinutes, 1)

    Write-Host ''
    Write-Host "  Agent finished in $minutes min (exit code $agentExit). Checking the result..." -ForegroundColor Cyan
    $problems = @()
    if ($agentExit -ne 0) { $problems += "the agent exited with code $agentExit (see the log)" }
    $inputAfter = Get-InputHashes
    foreach ($k in $inputBefore.Keys) { if ($inputAfter[$k] -ne $inputBefore[$k]) { $problems += "the export file data\$dbFolder\extracted\$k was changed" } }
    foreach ($c in @(Compare-Snapshot $snapshotBefore (Get-Snapshot))) { $problems += "file outside $catalogLabel was $c" }
    $problems += @(Test-Catalog)

    "`r`nChecks: " + $(if ($problems.Count) { $problems -join "`r`n" } else { 'all passed' }) | Add-Content $log
    Write-RunStatus $(if ($problems.Count) { 'failed' } else { 'passed' }) $problems.Count
    if ($problems.Count -eq 0) {
        Write-Host "  Done: $catalogLabel was generated and passed all checks." -ForegroundColor Green
        return 0
    }
    Write-Host "  The result has $($problems.Count) problem(s):" -ForegroundColor Red
    Write-Problems $problems
    if (@($problems | Where-Object { $_ -like 'file outside*' -or $_ -like 'the export file*' }).Count) {
        Write-Host '  Changed files are reported whoever changed them: generating a snapshot in MetaXtract or editing' -ForegroundColor Yellow
        Write-Host '  files while the agent runs also counts. If that was you, run again without doing so.' -ForegroundColor Yellow
    }
    Write-Host "  Review $catalogLabel and the log, then run again or fix by hand." -ForegroundColor Red
    return 1
}

try {
    $exitCode = Invoke-Main
} catch {
    Write-Host "  [ERROR] $($_.Exception.Message)" -ForegroundColor Red
    Write-Verbose $_.ScriptStackTrace
    $exitCode = 1
} finally {
    # An error or Ctrl+C while the agent ran: the page must not keep showing "running".
    if ($script:run -and $script:run.status -eq 'running') { Write-RunStatus 'stopped' }
}
if (-not $NoPause -and -not $List -and -not [Console]::IsInputRedirected -and -not [Console]::IsOutputRedirected) {
    Write-Host ''
    Read-Host '  Press Enter to close' | Out-Null
}
exit $exitCode
