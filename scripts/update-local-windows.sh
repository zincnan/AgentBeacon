#!/usr/bin/env bash
set -euo pipefail

repo="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
source_dir="$repo/dist/agentbeacon-win-x64"
target_dir=/mnt/d/Xsoftware/Mytools/agentbeacon-win-x64
build=true
dry_run=false

fail() {
    printf '更新失败：%s\n' "$*" >&2
    exit 1
}

while (($#)); do
    case "$1" in
        --no-build) build=false ;;
        --dry-run) dry_run=true ;;
        --target)
            (($# >= 2)) && [[ -n "$2" ]] || fail '--target 需要安装目录'
            target_dir=$2
            shift ;;
        -h|--help)
            printf '%s\n' '用法：bash scripts/update-local-windows.sh [--no-build] [--dry-run] [--target 安装目录]' \
                '默认重新打包并更新本机 D:\Xsoftware\Mytools\agentbeacon-win-x64。' \
                '  --no-build  使用已有的 dist 发布包。' \
                '  --dry-run   检查已有发布包和目标目录，只列出计划复制的文件。'
            exit 0 ;;
        *) fail "未知选项 $1，运行 --help 查看用法" ;;
    esac
    shift
done

command -v wslpath >/dev/null && command -v powershell.exe >/dev/null \
    || fail '请在本机 WSL 终端运行，且确保可以调用 powershell.exe'
[[ -d "$target_dir" ]] || fail "找不到安装目录 $target_dir"
target_dir="$(realpath -- "$target_dir")"
if [[ -d "$source_dir" && "$target_dir" == "$(realpath -- "$source_dir")" ]]; then
    fail '安装目录与发布目录相同'
fi
[[ -f "$target_dir/agentbeacon.json" && -f "$target_dir/indicator/agentbeacon-indicator.exe" \
    && -f "$target_dir/receiver/agentbeacon-receiver.exe" ]] \
    || fail '目标目录缺少 AgentBeacon 程序或 agentbeacon.json，请确认是已有安装目录'
[[ -w "$target_dir" ]] || fail "当前用户无法写入 $target_dir"
for program in indicator/agentbeacon-indicator.exe receiver/agentbeacon-receiver.exe \
    receiver/agentbeacon-receiver-launcher.exe install.ps1; do
    if [[ -e "$target_dir/$program" && ! -w "$target_dir/$program" ]]; then
        fail "目标文件不可写：$target_dir/$program"
    fi
done
win_target="$(wslpath -w "$target_dir")"

if [[ "$build" == true && "$dry_run" == false ]]; then
    bash "$repo/scripts/dist.sh"
fi

for required in install.ps1 indicator/agentbeacon-indicator.exe \
    receiver/agentbeacon-receiver.exe receiver/agentbeacon-receiver-launcher.exe; do
    [[ -s "$source_dir/$required" ]] || fail "发布包缺少 $required，请先运行 bash scripts/dist.sh"
done

shopt -s dotglob nullglob
files=()
for item in "$source_dir"/*; do
    case "${item##*/}" in
        agentbeacon.json|indicator-state.json|indicator-state.json.*.tmp|lamp-labels.json|receiver.pid) ;;
        *) files+=("$item") ;;
    esac
done

printf '安装目录：%s\n' "$target_dir"
printf '保留配置：agentbeacon.json、indicator-state.json 和旧版 lamp-labels.json\n'
if [[ "$dry_run" == true ]]; then
    printf '将复制：%s\n' "${files[@]##*/}"
    exit 0
fi

printf '正在停止此安装目录的 AgentBeacon…\n'
AGENTBEACON_UPDATE_ROOT="$win_target" \
WSLENV="${WSLENV:+$WSLENV:}AGENTBEACON_UPDATE_ROOT/w" \
powershell.exe -NoProfile -NonInteractive -Command '
    $ErrorActionPreference = "Stop"
    $root = $env:AGENTBEACON_UPDATE_ROOT
    foreach ($entry in @("indicator\agentbeacon-indicator.exe", "receiver\agentbeacon-receiver-launcher.exe", "receiver\agentbeacon-receiver.exe")) {
        $path = Join-Path $root $entry
        $name = [IO.Path]::GetFileNameWithoutExtension($path)
        foreach ($process in (Get-Process -Name $name -ErrorAction SilentlyContinue)) {
            if ($process.Path -ne $path) { continue }
            Stop-Process -InputObject $process -Force
            if (-not $process.WaitForExit(10000)) { throw "Still running: $path" }
        }
    }
' || fail '停止 Windows 进程失败，文件未复制'

printf '正在复制新版程序…\n'
cp -r -t "$target_dir" -- "${files[@]}" || fail '复制未完成，修复报错后重新运行更新脚本'

printf '正在启动 Windows 端…\n'
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass \
    -File "$win_target\install.ps1" || fail '安装脚本报错，请检查上方输出'
printf '更新完成：%s\n' "$target_dir"
