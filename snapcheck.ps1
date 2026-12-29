# PC Manager - picture check before a release (the user asked on 2026-12-28).
# Builds this code, draws every face, pop-out and window with --snapshot, does the same with the
# installed release (or a folder of PNGs given as -Old), and compares them picture by picture.
# Writes report.html (before / after / changes in red, most-changed first) and opens it.
# Live readings (CPU graph, clock, weather) differ from run to run, so small changes in those
# areas are expected; a picture changed a lot, or one that's new or missing, is what to look at.
#
#   .\snapcheck.ps1                        # against the installed release
#   .\snapcheck.ps1 -Old D:\some\snapshots # against an earlier snapshot folder
#   .\snapcheck.ps1 -NoOpen                # don't open the report
param(
    [string]$Old,
    [string]$Out = (Join-Path $env:TEMP 'pcm-snapcheck'),
    [switch]$NoOpen
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

if (Test-Path $Out) { Remove-Item -Recurse -Force $Out }
$null = New-Item -ItemType Directory -Force $Out
$newDir = Join-Path $Out 'new'
$diffDir = Join-Path $Out 'diff'
$null = New-Item -ItemType Directory -Force $newDir, $diffDir

function Invoke-Snapshot($exe, $dir) {
    $null = New-Item -ItemType Directory -Force $dir
    Write-Host "Snapshot: $exe"
    $p = Start-Process -FilePath $exe -ArgumentList "--snapshot=`"$dir`"" -PassThru
    if (-not $p.WaitForExit(180000)) { $p.Kill(); throw "Snapshot took over 3 minutes: $exe" }
    if (Test-Path (Join-Path $dir 'error.txt')) { throw "Snapshot failed: " + (Get-Content (Join-Path $dir 'error.txt') -Raw) }
}

# The "before" pictures.
if ($Old) {
    if (-not (Test-Path $Old)) { throw "No folder $Old" }
    $oldDir = (Resolve-Path $Old).Path
    $oldName = $oldDir
} else {
    $installed = Join-Path $env:LOCALAPPDATA 'Programs\PC Manager\PCManager.exe'
    if (-not (Test-Path $installed)) { throw "PC Manager isn't installed; pass -Old <folder of PNGs>" }
    $oldDir = Join-Path $Out 'old'
    Invoke-Snapshot $installed $oldDir
    $oldName = 'installed ' + (Get-Item $installed).VersionInfo.ProductVersion
}

# The "after" pictures: this code, built fresh.
$buildDir = Join-Path $Out 'build'
& (Join-Path $root 'build.ps1') $buildDir | Out-Null
# A copy outside the install folder counts as portable and reads its own (empty) PCManager.ini, so
# it would draw at the default size with no city. An (empty) unins000.exe beside it makes it read
# your real settings in %APPDATA%\PCManager like the installed copy; --snapshot never writes them.
$null = New-Item -ItemType File -Force (Join-Path $buildDir 'unins000.exe')
Invoke-Snapshot (Join-Path $buildDir 'PCManager.exe') $newDir

# The comparison, in C# (PowerShell loops are far too slow for pixels).
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
public static class SnapDiff
{
    // Returns the fraction of pixels that changed (any channel by more than 24), and writes a
    // picture of the new one faded with the changes in red. -1 when the sizes differ.
    public static double Compare(string a, string b, string diffPath)
    {
        using (var x = new Bitmap(a))
        using (var y = new Bitmap(b))
        {
            if (x.Size != y.Size) return -1;
            int w = x.Width, h = x.Height;
            var r = new Rectangle(0, 0, w, h);
            var dx = x.LockBits(r, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var dy = y.LockBits(r, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var pa = new int[w * h]; var pb = new int[w * h];
            Marshal.Copy(dx.Scan0, pa, 0, pa.Length); Marshal.Copy(dy.Scan0, pb, 0, pb.Length);
            x.UnlockBits(dx); y.UnlockBits(dy);
            var outp = new int[w * h];
            long changed = 0;
            for (int i = 0; i < pa.Length; i++)
            {
                int p = pa[i], q = pb[i];
                bool diff = false;
                for (int s = 0; s < 32; s += 8)
                    if (Math.Abs(((p >> s) & 255) - ((q >> s) & 255)) > 24) { diff = true; break; }
                if (diff) { changed++; outp[i] = unchecked((int)0xFFFF2040); }
                else
                {
                    int g = (((q >> 16) & 255) + ((q >> 8) & 255) + (q & 255)) / 3 / 3 + 40;
                    outp[i] = unchecked((int)(0xFF000000u | (uint)(g << 16) | (uint)(g << 8) | (uint)g));
                }
            }
            if (changed > 0)
                using (var d = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                {
                    var dd = d.LockBits(r, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                    Marshal.Copy(outp, 0, dd.Scan0, outp.Length);
                    d.UnlockBits(dd);
                    d.Save(diffPath, ImageFormat.Png);
                }
            return changed / (double)(w * h);
        }
    }
}
'@

$names = @(Get-ChildItem $oldDir -Filter *.png | ForEach-Object Name) + @(Get-ChildItem $newDir -Filter *.png | ForEach-Object Name) | Sort-Object -Unique
$rows = foreach ($n in $names) {
    $a = Join-Path $oldDir $n; $b = Join-Path $newDir $n
    if (-not (Test-Path $a)) { [pscustomobject]@{ Name = $n; Status = 'new'; Changed = 1.0 }; continue }
    if (-not (Test-Path $b)) { [pscustomobject]@{ Name = $n; Status = 'missing'; Changed = 1.0 }; continue }
    $c = [SnapDiff]::Compare($a, $b, (Join-Path $diffDir $n))
    if ($c -lt 0) { [pscustomobject]@{ Name = $n; Status = 'size changed'; Changed = 1.0 } }
    elseif ($c -eq 0) { [pscustomobject]@{ Name = $n; Status = 'same'; Changed = 0.0 } }
    else { [pscustomobject]@{ Name = $n; Status = 'changed'; Changed = $c } }
}
$rows = @($rows | Sort-Object @{ Expression = { if ($_.Status -in 'new', 'missing', 'size changed') { 0 } else { 1 } } }, @{ Expression = 'Changed'; Descending = $true })

function Get-Uri($p) { ([Uri](Resolve-Path $p).Path).AbsoluteUri }
$sb = New-Object System.Text.StringBuilder
$null = $sb.Append(@"
<!DOCTYPE html><html><head><meta charset="utf-8"><title>PC Manager picture check</title><style>
body{font:14px 'Segoe UI',sans-serif;background:#14162a;color:#e8e8f4;margin:24px}
h1{font-size:20px;margin:0 0 4px} .sub{color:#9aa0c0;margin-bottom:18px}
.card{background:#1e2140;border-radius:12px;padding:14px;margin:0 0 16px}
.head{display:flex;gap:12px;align-items:baseline;margin-bottom:10px} .name{font-weight:600}
.tag{border-radius:10px;padding:1px 9px;font-size:12px} .big{background:#c8324a} .small{background:#2c6e5a} .odd{background:#b06a10}
.pics{display:flex;gap:10px;align-items:flex-start;overflow-x:auto} .pics div{color:#9aa0c0;font-size:12px}
.pics img{display:block;max-width:420px;border:1px solid #333a66;margin-top:4px;background:#000}
.same{color:#9aa0c0;line-height:1.7}
</style></head><body><h1>Picture check</h1>
"@)
$changed = @($rows | Where-Object Status -ne 'same')
$big = @($rows | Where-Object { $_.Status -ne 'same' -and $_.Changed -ge 0.02 })
$null = $sb.Append("<div class='sub'>Before: $([Net.WebUtility]::HtmlEncode($oldName)) &middot; After: this code &middot; $($names.Count) pictures, $($changed.Count) changed, $($big.Count) changed by 2% or more</div>")
foreach ($r in $changed) {
    $pct = if ($r.Status -eq 'changed') { '{0:0.00}% of pixels' -f ($r.Changed * 100) } else { $r.Status }
    $cls = if ($r.Status -ne 'changed') { 'odd' } elseif ($r.Changed -ge 0.02) { 'big' } else { 'small' }
    $null = $sb.Append("<div class='card'><div class='head'><span class='name'>$($r.Name)</span><span class='tag $cls'>$pct</span></div><div class='pics'>")
    $a = Join-Path $oldDir $r.Name; $b = Join-Path $newDir $r.Name; $d = Join-Path $diffDir $r.Name
    if (Test-Path $a) { $null = $sb.Append("<div>Before<img src='$(Get-Uri $a)'></div>") }
    if (Test-Path $b) { $null = $sb.Append("<div>After<img src='$(Get-Uri $b)'></div>") }
    if (Test-Path $d) { $null = $sb.Append("<div>Changes in red<img src='$(Get-Uri $d)'></div>") }
    $null = $sb.Append("</div></div>")
}
$same = @($rows | Where-Object Status -eq 'same' | ForEach-Object Name)
if ($same.Count) { $null = $sb.Append("<div class='card'><div class='head'><span class='name'>The same ($($same.Count))</span></div><div class='same'>" + ($same -join ' &middot; ') + "</div></div>") }
$null = $sb.Append('</body></html>')
$report = Join-Path $Out 'report.html'
[IO.File]::WriteAllText($report, $sb.ToString(), (New-Object Text.UTF8Encoding $false))

Write-Host ("{0} pictures: {1} changed ({2} by 2% or more), {3} the same" -f $names.Count, $changed.Count, $big.Count, $same.Count)
foreach ($r in ($changed | Select-Object -First 12)) {
    $pct = if ($r.Status -eq 'changed') { '{0:0.00}%' -f ($r.Changed * 100) } else { $r.Status }
    Write-Host ("  {0,-34} {1}" -f $r.Name, $pct)
}
Write-Host "Report: $report"
if (-not $NoOpen) { Start-Process $report }
