# Static privacy checks for Lumikeep. Exit 1 when a rule is broken.
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')
$src = Join-Path $root 'src'
$files = Get-ChildItem $src -Recurse -Include *.cs | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' }
$findings = @()

# 1. Only ChatTransport.cs may touch HttpClient send APIs.
foreach ($f in $files) {
    # HTTP-specific sends only (AssistantService.SendAsync is the chat loop, not a network call).
    $hits = Select-String -Path $f.FullName -Pattern 'HttpRequestMessage|\.(PostAsync|PutAsync|PatchAsync|PostAsJsonAsync|PutAsJsonAsync|GetStreamAsync)\(|[Hh]ttp\w*\.SendAsync\(|[Cc]lient\.SendAsync\(|WebSocket|UploadData|UploadFile' -AllMatches
    foreach ($h in $hits) {
        if ($f.Name -ne 'ChatTransport.cs') { $findings += "network call outside ChatTransport: $($f.Name):$($h.LineNumber)" }
    }
}
# 2. The single POST helper must run the guard.
$transport = Get-ChildItem $src -Recurse -Filter ChatTransport.cs | Select-Object -First 1
if (-not $transport -or -not (Select-String -Path $transport.FullName -Pattern 'PrivacyGuard\.AssertTextOnly' -Quiet)) {
    $findings += 'ChatTransport.cs does not call PrivacyGuard.AssertTextOnly'
}
# 3. No base64 / image bytes in AI-facing code.
foreach ($f in $files | Where-Object { $_.FullName -match '\\(Ai|Analysis)\\' }) {
    $hits = Select-String -Path $f.FullName -Pattern 'Convert\.ToBase64String|image_url|data:image'
    foreach ($h in $hits) {
        if ($f.Name -ne 'PrivacyGuard.cs') { $findings += "image encoding in AI code: $($f.Name):$($h.LineNumber)" }
    }
}
# 4. No logging of prompts or payloads.
foreach ($f in $files) {
    $hits = Select-String -Path $f.FullName -Pattern '(Debug|Console|Trace)\.Write(Line)?\(.*(payload|body|prompt|messages)' -CaseSensitive:$false
    foreach ($h in $hits) { $findings += "possible prompt logging: $($f.Name):$($h.LineNumber)" }
}
if ($findings.Count -eq 0) { Write-Host 'privacy audit: no findings' -ForegroundColor Green; exit 0 }
$findings | ForEach-Object { Write-Host "FINDING: $_" -ForegroundColor Red }
exit 1
