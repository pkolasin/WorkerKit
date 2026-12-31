#!/usr/bin/env bash
# Unloads one launchd job and removes its plist. Instance data and configuration stay
# unless --purge is given. Experimental: verified on a macOS CI runner, not yet on a real Mac.
#
#   sudo ./deploy/launchd/uninstall.sh
#   sudo ./deploy/launchd/uninstall.sh --instance ares
#   sudo ./deploy/launchd/uninstall.sh --instance ares --purge
#   ./deploy/launchd/uninstall.sh --agent --dry-run
set -euo pipefail

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=workerkit-app.sh
source "${script_dir}/workerkit-app.sh"

manifest="$(workerkit_manifest_path)"
kebab="$(workerkit_manifest_get "$manifest" kebabName)"
install_dir="$(workerkit_manifest_get "$manifest" linuxInstallPath)"
instances_root="$(workerkit_manifest_get "$manifest" linuxInstancesRoot)"

instance="default"
dry_run=0
agent=0
purge=0

usage() {
  echo "Usage: uninstall.sh [--instance NAME] [--install-dir DIR] [--instances-root DIR] [--agent] [--purge] [--dry-run]" >&2
  exit 1
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --dry-run) dry_run=1; shift ;;
    --agent) agent=1; shift ;;
    --purge) purge=1; shift ;;
    --instance)
      [[ $# -ge 2 ]] || usage
      instance="$2"
      shift 2
      ;;
    --install-dir)
      [[ $# -ge 2 ]] || usage
      install_dir="$2"
      shift 2
      ;;
    --instances-root)
      [[ $# -ge 2 ]] || usage
      instances_root="$2"
      shift 2
      ;;
    -h|--help) usage ;;
    *)
      echo "Unexpected argument: $1" >&2
      usage
      ;;
  esac
done

workerkit_validate_instance "$instance"
workerkit_require_privilege "$agent" "$dry_run"
workerkit_resolve_mode "$agent"

label="$(workerkit_label "$kebab" "$instance")"
plist_dest="${wk_plist_dir}/${label}.plist"
if [[ "$instance" == "default" ]]; then
  instance_dir="$install_dir"
else
  instance_dir="${instances_root}/${instance}"
fi

workerkit_bootout "$wk_domain" "$label" "$dry_run"
if [[ "$dry_run" -eq 1 ]]; then
  echo "dry-run: rm -f ${plist_dest}"
else
  rm -f "$plist_dest"
fi

if [[ "$purge" -eq 1 ]]; then
  if [[ "$instance" == "default" ]]; then
    for sub in logs data temp; do
      if [[ "$dry_run" -eq 1 ]]; then
        echo "dry-run: rm -rf ${instance_dir}/${sub}"
      else
        rm -rf "${instance_dir:?}/${sub}"
      fi
    done
  else
    if [[ "$dry_run" -eq 1 ]]; then
      echo "dry-run: rm -rf ${instance_dir}"
    else
      rm -rf "${instance_dir:?}"
    fi
  fi
else
  echo "Kept configuration and data in ${instance_dir}. Pass --purge to delete them."
fi
