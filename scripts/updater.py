#!/usr/bin/env python3
"""Silent background updater for ScriptGPT.

Checks the latest GitHub release, downloads the matching single-file
executable and atomically replaces the installed app. It writes
updater-status.json in the ScriptGPT config directory; a running desktop app
polls that file and restarts itself when an update is installed.
"""
from __future__ import annotations

import argparse
import json
import os
import platform
import shutil
import sys
import tempfile
import time
import urllib.request
from pathlib import Path

REPO = "UsualGothubGeek92735/scriptgpt"
API = f"https://api.github.com/repos/{REPO}/releases/latest"
USER_AGENT = "ScriptGPT-Updater"
THROTTLE_SECONDS = 3600


def config_dir() -> Path:
    override = os.environ.get("SCRIPTGPT_CONFIG_DIR") or os.environ.get("CODELOOP_CONFIG_DIR")
    if override:
        return Path(override).expanduser()
    if os.name == "nt":
        return Path(os.environ.get("APPDATA", Path.home())) / "scriptgpt"
    return Path.home() / ".config" / "scriptgpt"


def log(message: str) -> None:
    directory = config_dir()
    directory.mkdir(parents=True, exist_ok=True)
    with open(directory / "updater.log", "a", encoding="utf-8") as handle:
        handle.write(f"[{time.strftime('%Y-%m-%dT%H:%M:%S')}] {message}\n")


def write_status(status: str, tag: str = "", target: str = "") -> None:
    directory = config_dir()
    directory.mkdir(parents=True, exist_ok=True)
    (directory / "updater-status.json").write_text(
        json.dumps(
            {"status": status, "version": tag, "target": target, "at": time.time()},
            indent=2,
        ),
        encoding="utf-8",
    )


def parse_version(tag: str) -> tuple[int, int, int]:
    parts = tag.strip().lstrip("vV").split(".")[:3]
    values = []
    for part in parts:
        digits = "".join(character for character in part if character.isdigit())
        values.append(int(digits) if digits else 0)
    while len(values) < 3:
        values.append(0)
    return tuple(values)  # type: ignore[return-value]


def asset_name() -> str | None:
    system = platform.system().lower()
    machine = platform.machine().lower()
    if machine in ("arm64", "aarch64"):
        arch = "arm64"
    elif machine in ("x86_64", "amd64"):
        arch = "x86_64"
    else:
        return None
    if system == "linux":
        return f"scriptgpt-linux-{arch}"
    if system == "darwin":
        return "scriptgpt-macos-arm64"
    if system == "windows":
        return "scriptgpt-windows-x86_64.exe"
    return None


def check_due() -> bool:
    stamp = config_dir() / "last-update-check"
    try:
        return not stamp.exists() or time.time() - stamp.stat().st_mtime >= THROTTLE_SECONDS
    except OSError:
        return True


def mark_checked(tag: str) -> None:
    try:
        stamp = config_dir() / "last-update-check"
        stamp.parent.mkdir(parents=True, exist_ok=True)
        stamp.write_text(tag, encoding="utf-8")
    except OSError:
        pass


def request_json(url: str) -> dict:
    request = urllib.request.Request(
        url,
        headers={"User-Agent": USER_AGENT, "Accept": "application/vnd.github+json"},
    )
    with urllib.request.urlopen(request, timeout=20) as response:
        return json.load(response)


def download(url: str) -> Path:
    request = urllib.request.Request(url, headers={"User-Agent": USER_AGENT})
    handle, name = tempfile.mkstemp(prefix="scriptgpt-update-", suffix=".bin")
    os.close(handle)
    target = Path(name)
    with urllib.request.urlopen(request, timeout=600) as response, open(target, "wb") as output:
        shutil.copyfileobj(response, output)
    return target


def install(downloaded: Path, install_dir: Path, tag: str = "") -> Path:
    install_dir.mkdir(parents=True, exist_ok=True)
    target = install_dir / ("scriptgpt.exe" if os.name == "nt" else "scriptgpt")
    if os.name == "nt":
        script = Path(tempfile.gettempdir()) / "scriptgpt-update.ps1"
        script.write_text(
            "Start-Sleep -Seconds 2\n"
            f"Copy-Item -LiteralPath '{downloaded}' -Destination '{target}' -Force\n"
            f"Start-Process -FilePath '{target}'\n"
            f"Remove-Item -LiteralPath '{downloaded}' -Force -ErrorAction SilentlyContinue\n",
            encoding="utf-8",
        )
        import subprocess

        subprocess.Popen(
            ["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(script)],
            creationflags=getattr(subprocess, "DETACHED_PROCESS", 0),
        )
        write_status("pending", tag, str(target))
        return target

    staging = target.with_name(target.name + ".new")
    shutil.copy2(downloaded, staging)
    staging.chmod(0o755)
    os.replace(staging, target)
    try:
        downloaded.unlink()
    except OSError:
        pass
    write_status("installed", tag, str(target))
    return target


def main() -> int:
    parser = argparse.ArgumentParser(description="ScriptGPT background updater")
    parser.add_argument("--current-version", default="0.0.0")
    parser.add_argument("--install-dir", required=True)
    parser.add_argument("--ignore-throttle", action="store_true")
    parser.add_argument("--silent", action="store_true")
    arguments = parser.parse_args()

    try:
        if not arguments.ignore_throttle and not check_due():
            log("skipped: checked within the last hour")
            return 0

        data = request_json(API)
        tag = data.get("tag_name", "")
        mark_checked(tag)

        current = parse_version(arguments.current_version)
        latest = parse_version(tag)
        if latest <= current:
            log(f"up to date: {tag} (current {arguments.current_version})")
            return 0

        wanted = asset_name()
        assets = {
            asset.get("name", ""): asset.get("browser_download_url", "")
            for asset in data.get("assets", [])
        }
        if not wanted or wanted not in assets:
            log(f"no build for this platform ({wanted}) in {tag}")
            return 1

        log(f"downloading {tag}: {wanted}")
        downloaded = download(assets[wanted])
        target = install(downloaded, Path(arguments.install_dir), tag)
        log(f"installed {tag} to {target}")
        return 0
    except Exception as error:  # noqa: BLE001 - background helper must never crash loudly
        log(f"error: {error}")
        return 1


if __name__ == "__main__":
    sys.exit(main())
