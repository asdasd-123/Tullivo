param(
    [Parameter(Mandatory)][string]$Python,
    [Parameter(Mandatory)][string]$ModelsDirectory
)
$ErrorActionPreference = 'Stop'
if (!(Test-Path -LiteralPath $Python -PathType Leaf)) { throw 'Pass -Python pointing to a Python environment with PyTorch, Ultralytics, MegaDetector, OpenCV and Pillow.' }
if (!(Test-Path -LiteralPath $ModelsDirectory -PathType Container)) { throw 'Pass -ModelsDirectory pointing to the downloaded model weights.' }
& $Python -c 'import importlib.metadata as m, torch; [m.version(n) for n in ["ultralytics", "megadetector", "opencv-python", "pillow"]]; print("Analysis runtime ready; CUDA:", torch.cuda.is_available())'
if ($LASTEXITCODE -ne 0) { throw 'Analysis dependencies are missing.' }
$analysisRoot = Join-Path $env:LOCALAPPDATA 'Tullivo/Prototype'
New-Item -ItemType Directory -Force -Path $analysisRoot | Out-Null
@{ python = (Resolve-Path -LiteralPath $Python).Path; modelsDirectory = (Resolve-Path -LiteralPath $ModelsDirectory).Path } |
    ConvertTo-Json | Set-Content -LiteralPath (Join-Path $analysisRoot 'analysis-runtime.json') -Encoding utf8
Write-Host 'Local analysis configured. Model checksums are verified when analysis starts.'
