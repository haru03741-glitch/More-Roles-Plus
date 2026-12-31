# 効果音 (Resources/Sounds/*.wav) を Opus に詰めて build/sounds/*.mrps へ書く (DLL を軽くするため)。
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools/pack-sounds.ps1 [-Native <MrpNative.dll>]
# 詰めるのは C++ の部品 (native/src/sfx_codec.cpp の mrp_sfx_pack)。WAV より新しい .mrps はそのまま使う
param([string]$Native)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $Native) { $Native = Join-Path $root 'build\native\win-x64\MrpNative.dll' }
if (-not (Test-Path $Native)) { Write-Host "pack-sounds: no native ($Native)"; exit 1 }
$src = Join-Path $root 'Resources\Sounds'
$out = Join-Path $root 'build\sounds'
New-Item -ItemType Directory -Force $out | Out-Null
# 詰め直すのは音の詰め方が変わった時だけ (部品の DLL は水や録画を直しても新しくなり、そのたびに全部詰め直すと 1 分半かかる)
$codecTime = (@('native\src\sfx_codec.cpp', 'tools\opus-sources.txt') | ForEach-Object { (Get-Item (Join-Path $root $_)).LastWriteTimeUtc } | Measure-Object -Maximum).Maximum
# 途中で止まると書きかけが新しい物として残るので、別の名前で書いてから置き換える
function Write-Whole([string]$path, [byte[]]$bytes) {
    [System.IO.File]::WriteAllBytes("$path.tmp", $bytes)
    Move-Item -LiteralPath "$path.tmp" -Destination $path -Force
}
# 同じ PowerShell で 2 回読み込めないので、DLL の場所ごとに型の名前を変える
$type = 'MrpSfxPack' + [Math]::Abs($Native.GetHashCode())
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class $type {
    [DllImport(@"$Native", CallingConvention = CallingConvention.Cdecl)]
    public static extern int mrp_sfx_pack(byte[] wav, int len, int bitrate, byte[] output, int max);
}
"@
$packed = 0; $kept = 0; $raw = 0; $small = 0
foreach ($f in Get-ChildItem $src -Filter *.wav) {
    $dst = Join-Path $out ($f.BaseName + '.mrps')
    $raw += $f.Length
    if ((Test-Path $dst) -and (Get-Item $dst).LastWriteTimeUtc -gt $f.LastWriteTimeUtc -and (Get-Item $dst).LastWriteTimeUtc -gt $codecTime) {
        $kept++; $small += (Get-Item $dst).Length; continue
    }
    $b = [System.IO.File]::ReadAllBytes($f.FullName)
    $buf = New-Object byte[] ([Math]::Max(65536, $b.Length))
    $n = Invoke-Expression "[$type]::mrp_sfx_pack(`$b, `$b.Length, 64000, `$buf, `$buf.Length)"
    if ($n -le 0) { Write-Host "pack-sounds: ERR $($f.Name) ($n)"; exit 1 }
    $o = New-Object byte[] $n
    [Array]::Copy($buf, $o, $n)
    Write-Whole $dst $o
    $packed++; $small += $n
}
# 3D の模型 (Resources/Flight/*.mrpm) は gzip にして build/flight へ (ModelBank が読む時に戻す)
$fsrc = Join-Path $root 'Resources\Flight'
$fout = Join-Path $root 'build\flight'
New-Item -ItemType Directory -Force $fout | Out-Null
$fraw = 0; $fsmall = 0
foreach ($f in Get-ChildItem $fsrc -Filter *.mrpm) {
    $dst = Join-Path $fout $f.Name
    $fraw += $f.Length
    if (-not ((Test-Path $dst) -and (Get-Item $dst).LastWriteTimeUtc -gt $f.LastWriteTimeUtc)) {
        $ms = New-Object System.IO.MemoryStream
        $gz = New-Object System.IO.Compression.GZipStream($ms, [System.IO.Compression.CompressionLevel]::Optimal)
        $b = [System.IO.File]::ReadAllBytes($f.FullName)
        $gz.Write($b, 0, $b.Length)
        $gz.Close()
        Write-Whole $dst $ms.ToArray()
    }
    $fsmall += (Get-Item $dst).Length
}
foreach ($m in Get-ChildItem $fout -Filter *.mrpm) {
    if (-not (Test-Path (Join-Path $fsrc $m.Name))) { Remove-Item $m.FullName }
}
Write-Host ("pack-flight: {0:N1}MB -> {1:N1}MB" -f ($fraw / 1MB), ($fsmall / 1MB))
# 元の WAV が消えた .mrps は捨てる
foreach ($m in Get-ChildItem $out -Filter *.mrps) {
    if (-not (Test-Path (Join-Path $src ($m.BaseName + '.wav')))) { Remove-Item $m.FullName }
}
Write-Host ("pack-sounds: {0} packed, {1} kept, {2:N1}MB -> {3:N1}MB" -f $packed, $kept, ($raw / 1MB), ($small / 1MB))
