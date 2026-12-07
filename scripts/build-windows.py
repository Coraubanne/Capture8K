import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
from zipfile import ZIP_DEFLATED, ZipFile


ROOT = Path(__file__).resolve().parents[1]


def build(architecture, destination):
    with (ROOT / "extension/manifest.json").open(encoding="utf-8") as file:
        version = json.load(file)["version"]
    with (ROOT / "extension-firefox/manifest.json").open(encoding="utf-8") as file:
        if json.load(file)["version"] != version:
            raise ValueError("Chrome and Firefox versions differ")

    destination.mkdir(parents=True, exist_ok=True)
    archive = destination / f"Capture8K-Windows-{architecture}-v{version}.zip"
    with TemporaryDirectory(prefix="capture8k-build-") as directory:
        publish = Path(directory)
        subprocess.run(
            [
                os.environ.get("CAPTURE8K_DOTNET", "dotnet"), "publish",
                str(ROOT / "windows/Capture8K.Windows.csproj"), "-c", "Release",
                "-r", f"win-{architecture}", "--self-contained", "true", "-o", str(publish),
                "-p:PublishSingleFile=true", "-p:EnableCompressionInSingleFile=true",
                "-p:IncludeNativeLibrariesForSelfExtract=true", "-p:DebugType=none",
                f"-p:Version={version}",
            ],
            check=True,
        )
        with ZipFile(archive, "w", ZIP_DEFLATED) as package:
            package.write(publish / "Capture8K.exe", "Capture8K.exe")
            package.write(ROOT / "windows/README.md", "README.md")
            package.writestr("Install Capture8K.cmd", '@echo off\r\nstart "" "%~dp0Capture8K.exe" --install\r\n')
            for name, folder in (("Chrome", "extension"), ("Firefox", "extension-firefox")):
                root = ROOT / folder
                for file in sorted(root.rglob("*")):
                    relative = file.relative_to(root)
                    if file.is_file() and all(not part.startswith(".") for part in relative.parts):
                        package.write(file, (Path(name) / relative).as_posix())
        with ZipFile(archive) as package:
            bad_file = package.testzip()
            if bad_file:
                raise ValueError(f"Corrupt ZIP entry: {bad_file}")
    with archive.open("rb") as file:
        checksum = hashlib.file_digest(file, "sha256").hexdigest()
    archive.with_suffix(".zip.sha256").write_text(f"{checksum}  {archive.name}\n", encoding="ascii", newline="\n")
    print(archive)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Build a Capture8K for Windows ZIP.")
    parser.add_argument("architecture", choices=["x64", "arm64"])
    parser.add_argument("--output", type=Path, default=ROOT / "outputs")
    args = parser.parse_args()
    build(args.architecture, args.output)
