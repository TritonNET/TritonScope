# Builds the TritonScope PNGs and Windows .ico from the two SVG sources in this folder.
#   tritonscope.svg        full design, used for 64 px and up
#   tritonscope-small.svg  simplified design (no grid or glow, thicker trace), used for 48 px and below
# Needs Microsoft Edge (renders the SVGs) and Python with Pillow (resizes and writes the .ico).
# Usage: .\build-icons.ps1
$ErrorActionPreference = 'Stop'
$dir = $PSScriptRoot
$work = Join-Path $env:TEMP 'tritonscope-icons'
New-Item -ItemType Directory -Force $work | Out-Null

$edge = 'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe'
foreach ($name in 'tritonscope', 'tritonscope-small') {
    $svg = Join-Path $dir "$name.svg"
    $png = Join-Path $work "$name-1024.png"
    Remove-Item $png -ErrorAction SilentlyContinue
    $a = @('--headless=new', '--disable-gpu', '--hide-scrollbars', '--force-device-scale-factor=1',
           '--default-background-color=00000000', '--window-size=1024,1024',
           "--user-data-dir=$work\edge-profile", "--screenshot=$png", "file:///$($svg -replace '\\', '/')")
    Start-Process -FilePath $edge -ArgumentList $a -Wait -WindowStyle Hidden
    if (-not (Test-Path $png)) { throw "Edge did not render $svg" }
}

@'
import os, sys
from PIL import Image
work, out = sys.argv[1], sys.argv[2]
full = Image.open(os.path.join(work, "tritonscope-1024.png")).convert("RGBA")
small = Image.open(os.path.join(work, "tritonscope-small-1024.png")).convert("RGBA")

def icon(size):
    src = small if size <= 48 else full
    return src if size == 1024 else src.resize((size, size), Image.LANCZOS)

png_dir = os.path.join(out, "png")
os.makedirs(png_dir, exist_ok=True)
for s in (16, 20, 24, 32, 40, 48, 64, 96, 128, 256, 512, 1024):
    icon(s).save(os.path.join(png_dir, f"tritonscope-{s}.png"), optimize=True)

ico_sizes = (16, 20, 24, 32, 40, 48, 64, 256)
frames = [icon(s) for s in ico_sizes]
frames[-1].save(os.path.join(out, "tritonscope.ico"), format="ICO",
                sizes=[(s, s) for s in ico_sizes], append_images=frames[:-1])
print("wrote", png_dir, "and tritonscope.ico")
'@ | python - $work $dir
