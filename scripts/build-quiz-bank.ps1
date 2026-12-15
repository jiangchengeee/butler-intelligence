param(
    [string]$Url = "https://xiaolincoding.com/",
    [int]$MaxPages = 40,
    [int]$PerPage = 4,
    [string]$Output = "$env:APPDATA\Butler\knowledge.json",
    [string]$Model = "deepseek-chat",
    [switch]$Force
)

# Crawl a site's article pages and generate multiple-choice questions with DeepSeek.
# Usage:
#   powershell -ExecutionPolicy Bypass -File scripts/build-quiz-bank.ps1
#   powershell -ExecutionPolicy Bypass -File scripts/build-quiz-bank.ps1 -MaxPages 80 -PerPage 5
#   $env:DEEPSEEK_API_KEY must be set (User env or process env).

$ErrorActionPreference = "Stop"
$key = [Environment]::GetEnvironmentVariable("DEEPSEEK_API_KEY", "User")
if (-not $key) { $key = [Environment]::GetEnvironmentVariable("DEEPSEEK_API_KEY", "Process") }
if (-not $key) { throw "DEEPSEEK_API_KEY is not set." }

$root = [Uri]$Url
$hostName = $root.Host
$utf8 = New-Object System.Text.UTF8Encoding($false)

function Get-Bytes([string]$u) {
    $wc = New-Object System.Net.WebClient
    $wc.Headers.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/124")
    try { return $wc.DownloadData($u) } finally { $wc.Dispose() }
}

function Get-Html([string]$u) {
    try {
        $bytes = Get-Bytes $u
        return [Text.Encoding]::UTF8.GetString($bytes)
    } catch { return $null }
}

function Get-Text([string]$html) {
    $t = [regex]::Replace($html, "(?is)<script.*?</script>", " ")
    $t = [regex]::Replace($t, "(?is)<style.*?</style>", " ")
    $t = [regex]::Replace($t, "(?is)<nav.*?</nav>|<footer.*?</footer>|<!--.*?-->", " ")
    $t = [regex]::Replace($t, "<[^>]+>", " ")
    $t = [System.Net.WebUtility]::HtmlDecode($t)
    $t = [regex]::Replace($t, "\s+", " ").Trim()
    if ($t.Length -gt 8000) { $t = $t.Substring(0, 8000) }
    return $t
}

function Get-Title([string]$html, [Uri]$uri) {
    $m = [regex]::Match($html, "(?is)<title[^>]*>(.*?)</title>")
    if ($m.Success) {
        $t = [System.Net.WebUtility]::HtmlDecode($m.Groups[1].Value).Trim()
        if ($t.Length -gt 0) { return $t }
    }
    return $uri.Host
}

function Excluded([string]$path) {
    $p = $path.ToLowerInvariant()
    $bad = @(".pdf", ".zip", ".exe", ".png", ".jpg", ".jpeg", ".gif", ".svg", ".css", ".js",
             "login", "logout", "account", "signup", "project", "other", "salary",
             "reader_nb", "cs_learn", "offer")
    foreach ($b in $bad) { if ($p.Contains($b)) { return $true } }
    return $false
}

function Link-Score([string]$path) {
    $p = $path.ToLowerInvariant()
    $score = 0
    foreach ($k in @("interview", "mysql", "redis", "network", "os", "cpp", "java", "python",
                     "agent", "rag", "algorithm", "golang", "backend")) {
        if ($p.Contains($k)) { $score += 10 }
    }
    return $score
}

function Extract-Links([string]$html, [Uri]$base) {
    $result = New-Object System.Collections.ArrayList
    $matches = [regex]::Matches($html, 'href\s*=\s*["'']([^"''#]+)["'']', "IgnoreCase")
    foreach ($m in $matches) {
        $raw = $m.Groups[1].Value.Trim()
        if ($raw.StartsWith("javascript:") -or $raw.StartsWith("mailto:")) { continue }
        $abs = $null
        if ([Uri]::TryCreate($base, $raw, [ref]$abs)) {
            if ($abs.Host -eq $hostName) { [void]$result.Add($abs) }
        }
    }
    return $result
}

function Ask-DeepSeek([string]$title, [string]$text, [int]$count) {
    $sys = "你是出题助手。根据给定的学习资料，出中文选择题。" +
           "只输出 json 数组，格式：" +
           "[{`"question`":`"题干`",`"options`":[`"A选项`",`"B选项`",`"C选项`",`"D选项`"]," +
           "`"answerIndex`":0,`"explanation`":`"解析`"}]。" +
           "每题 4 个选项、答案唯一；不要出浏览器/播放器/界面操作类题目；" +
           "不要出关于资料/书本/目录/章节/阅读方式/课程宣传的问题；" +
           "如果正文只是介绍、目录或广告，直接输出 []。"
    $usr = "资料标题：$title`n请出 $count 道题，覆盖核心知识点。`n`n资料正文：`n$text"
    $body = @{
        model = $Model
        messages = @(
            @{ role = "system"; content = $sys },
            @{ role = "user"; content = $usr }
        )
        temperature = 0
        response_format = @{ type = "json_object" }
    } | ConvertTo-Json -Depth 6

    for ($attempt = 1; $attempt -le 2; $attempt++) {
        try {
            $bytes = [Text.Encoding]::UTF8.GetBytes($body)
            $resp = Invoke-WebRequest -Uri "https://api.deepseek.com/chat/completions" `
                -Method Post -Headers @{ Authorization = "Bearer $key" } `
                -ContentType "application/json; charset=utf-8" -Body $bytes -TimeoutSec 90 `
                -UseBasicParsing
            $rawBytes = $resp.RawContentStream.ToArray()
            $payload = [Text.Encoding]::UTF8.GetString($rawBytes) | ConvertFrom-Json
            $content = $payload.choices[0].message.content
            if (-not $content) { return @() }
            $content = $content.Trim()
            if ($content.StartsWith('```')) {
                $content = [regex]::Replace($content, '^```[a-zA-Z]*\s*|```$', '').Trim()
            }
            $obj = $content | ConvertFrom-Json
            if ($obj.PSObject.Properties.Name -contains "questions") { $obj = $obj.questions }
            $out = New-Object System.Collections.ArrayList
            foreach ($q in $obj) {
                $question = [string]$q.question
                if (-not $question) { continue }
                if ($question -match "浏览器|播放器|标签页|刷新页面|界面操作") { continue }
                $opts = @($q.options | Where-Object { $_ })
                if ($opts.Count -lt 2) { continue }
                $idx = [int]$q.answerIndex
                if ($idx -lt 0 -or $idx -ge $opts.Count) { continue }
                [void]$out.Add(@{
                    Question = $question.Trim()
                    Options = @($opts)
                    AnswerIndex = $idx
                    Explanation = [string]$q.explanation
                })
                if ($out.Count -ge $count) { break }
            }
            return $out
        } catch {
            Start-Sleep -Seconds 2
        }
    }
    return @()
}

# Load existing bank
$sources = New-Object System.Collections.ArrayList
if ((Test-Path $Output) -and -not $Force) {
    try {
        $raw = [IO.File]::ReadAllText($Output)
        $raw = $raw.TrimStart([char]0xFEFF)
        $existing = $raw | ConvertFrom-Json
        foreach ($s in $existing) { [void]$sources.Add($s) }
    } catch {
        Write-Host "WARN: existing knowledge.json could not be parsed; starting fresh."
    }
}
$existingUrls = @{}
foreach ($s in $sources) { $existingUrls[[string]$s.Url] = $true }

# robots.txt
$robotsOk = $true
try {
    $robots = Get-Html ("{0}://{1}/robots.txt" -f $root.Scheme, $root.Host)
    if ($robots -and $robots -match 'Disallow:\s*/\s*($|\n)') { $robotsOk = $false }
} catch { }
if (-not $robotsOk) { throw "robots.txt disallows crawling; aborting." }

Write-Host "Crawling $Url (max $MaxPages pages, $PerPage questions each)..."

$queue = New-Object System.Collections.Generic.List[Uri]
$seen = New-Object System.Collections.Generic.HashSet[string]
[void]$queue.Add($root)

$pagesDone = 0
$totalNew = 0

while ($queue.Count -gt 0 -and $pagesDone -lt $MaxPages) {
    $uri = $queue[0]
    $queue.RemoveAt(0)
    $keyUrl = $uri.ToString()
    if ($seen.Contains($keyUrl)) { continue }
    [void]$seen.Add($keyUrl)

    $html = Get-Html $keyUrl
    if (-not $html) { continue }

    $links = Extract-Links $html $uri
    $sorted = $links | Sort-Object -Property @{ Expression = { Link-Score $_.AbsolutePath } } -Descending
    foreach ($l in $sorted) {
        if ($queue.Count -ge ($MaxPages * 3)) { break }
        if ($seen.Contains($l.ToString())) { continue }
        if (Excluded $l.AbsolutePath) { continue }
        [void]$queue.Add($l)
    }

    $text = Get-Text $html
    if ($text.Length -lt 300) { continue }
    $title = Get-Title $html $uri

    Write-Host ("[{0}/{1}] {2}" -f ($pagesDone + 1), $MaxPages, $title)
    $questions = Ask-DeepSeek $title $text $PerPage
    if ($questions.Count -eq 0) {
        Write-Host "  no questions generated, skipped"
        continue
    }

    $existingIdx = -1
    for ($i = 0; $i -lt $sources.Count; $i++) {
        if ([string]$sources[$i].Url -eq $keyUrl) { $existingIdx = $i; break }
    }
    $source = [ordered]@{
        Url = $keyUrl
        Title = $title
        FetchedAt = (Get-Date).ToString("o")
        Questions = @($questions)
    }
    if ($existingIdx -ge 0) { $sources[$existingIdx] = $source } else { [void]$sources.Add($source) }
    $pagesDone++
    $totalNew += $questions.Count
    Start-Sleep -Milliseconds 400
}

$dir = Split-Path -Parent $Output
if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
$json = $sources | ConvertTo-Json -Depth 8
[IO.File]::WriteAllText($Output, $json, $utf8)

Write-Host ""
Write-Host ("Done: {0} pages, {1} new questions, {2} sources total -> {3}" -f `
    $pagesDone, $totalNew, $sources.Count, $Output)
Write-Host "Restart Butler to load the updated bank."
