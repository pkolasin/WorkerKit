#!/usr/bin/env bash
# Updates binaries in the install directory. Same rules as deploy/systemd/update.sh:
# instance "default" (configuration in the install directory) is refused unless --default-instance
# is set. With that flag, appsettings*.json and instance data are kept.
# Experimental: verified on a macOS CI runner, not yet on a real Mac.
#
#   sudo ./deploy/launchd/update.sh /tmp/publish
#   sudo ./deploy/launchd/update.sh /tmp/publish --default-instance
#   ./deploy/launchd/update.sh /tmp/publish --agent --install-dir "$HOME/worker-kit-example" --dry-run
set -euo pipefail

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=workerkit-app.sh
source "${script_dir}/workerkit-app.sh"

manifest="$(workerkit_manifest_path)"
kebab="$(workerkit_manifest_get "$manifest" kebabName)"
exe="$(workerkit_manifest_get "$manifest" linuxExecutable)"
assembly_file="$(workerkit_manifest_get "$manifest" assemblyFile)"

publish_dir=""
install_dir="$(workerkit_manifest_get "$manifest" linuxInstallPath)"
instances_root="$(workerkit_manifest_get "$manifest" linuxInstancesRoot)"
default_instance=0
dry_run=0
agent=0

usage() {
  echo "Usage: update.sh <publish-dir> [--install-dir DIR] [--instances-root DIR] [--default-instance] [--agent] [--dry-run]" >&2
  exit 1
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --default-instance) default_instance=1; shift ;;
    --dry-run) dry_run=1; shift ;;
    --agent) agent=1; shift ;;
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
      if [[ -z "$publish_dir" ]]; then
        publish_dir="$1"
        shift
      else
        echo "Unexpected argument: $1" >&2
        usage
      fi
      ;;
  esac
done

if [[ -z "$publish_dir" ]]; then
  usage
fi
if [[ ! -d "$publish_dir" ]]; then
  echo "Publish directory not found: $publish_dir" >&2
  exit 1
fi

workerkit_require_privilege "$agent" "$dry_run"
workerkit_resolve_mode "$agent"

traces=""
for name in .lock logs data temp; do
  if [[ -e "$install_dir/$name" ]]; then
    traces="${traces} ${name}"
  fi
done

named_count=0
if [[ -d "$instances_root" ]]; then
  for dir in "$instances_root"/*/; do
    [[ -d "$dir" ]] || continue
    named_count=$((named_count + 1))
  done
fi

uses_default=0
if [[ -n "$traces" || "$named_count" -eq 0 ]]; then
  uses_default=1
fi

if [[ "$uses_default" -eq 1 && "$default_instance" -eq 0 ]]; then
  echo "Instance 'default' (configuration in $install_dir) is in use." >&2
  echo "Traces:${traces:- none}" >&2
  echo "A single-instance install is updated manually. Use --default-instance to update binaries only and keep appsettings*.json." >&2
  exit 1
fi

# Collect installed plists for this app.
labels=""
if [[ -d "$wk_plist_dir" ]]; then
  for plist in "$wk_plist_dir/${kebab}.plist" "$wk_plist_dir/${kebab}".*.plist; do
    [[ -f "$plist" ]] || continue
    base="$(basename "$plist" .plist)"
    labels="${labels} ${base}"
  done
fi

loaded=""
for label in $labels; do
  if workerkit_job_loaded "$wk_domain" "$label"; then
    loaded="${loaded} ${label}"
  fi
done

for label in $loaded; do
  workerkit_bootout "$wk_domain" "$label" "$dry_run"
done

if [[ "$dry_run" -eq 1 ]]; then
  echo "dry-run: copy ${publish_dir}/ to ${install_dir}/ (appsettings*.json, logs, data, and temp are kept)"
  if [[ -x "$publish_dir/$exe" || -x "$install_dir/$exe" ]]; then
    echo "dry-run: ${install_dir}/${exe} version"
  elif [[ -f "$publish_dir/$assembly_file" || -f "$install_dir/$assembly_file" ]]; then
    echo "dry-run: dotnet ${install_dir}/${assembly_file} version"
  fi
  echo "dry-run: verify code signature (no signing, no quarantine removal)"
else
  mkdir -p "$install_dir"
  for file in "$publish_dir"/* "$publish_dir"/.[!.]* "$publish_dir"/..?*; do
    [[ -e "$file" || -L "$file" ]] || continue
    base="$(basename "$file")"
    case "$base" in
      appsettings*.json|logs|data|temp|.lock|instance.pid) continue ;;
    esac
    rm -rf "${install_dir:?}/${base}"
    cp -Rp "$file" "${install_dir}/${base}"
    workerkit_clear_copied_access "$install_dir" "$install_dir/$base"
  done
  if [[ -x "$install_dir/$exe" ]]; then
    "$install_dir/$exe" version
  elif [[ -f "$install_dir/$assembly_file" ]]; then
    dotnet "$install_dir/$assembly_file" version
  else
    echo "No host binary in $install_dir (expected ${exe} or ${assembly_file})." >&2
    exit 1
  fi
  workerkit_verify_signature "$install_dir/$exe"
  if [[ "$agent" -eq 0 ]]; then
    # Remember who owned instance files. Preserve those owners after resetting the binaries to root.
    saved_paths=()
    saved_owners=()
    for item in "$install_dir/logs" "$install_dir/data" "$install_dir/temp" "$install_dir"/appsettings*.json; do
      if [[ -e "$item" && ! -L "$item" ]]; then
        if [[ "$(uname -s)" == "Darwin" ]]; then
          owner="$(stat -f '%u:%g' "$item")"
        else
          owner="$(stat -c '%u:%g' "$item")"
        fi
        saved_paths[${#saved_paths[@]}]="$item"
        saved_owners[${#saved_owners[@]}]="$owner"
      fi
    done
    chown -R root:wheel "$install_dir"
    chmod -R go-w "$install_dir"
    index=0
    while [[ "$index" -lt "${#saved_paths[@]}" ]]; do
      item="${saved_paths[$index]}"
      if [[ -d "$item" ]]; then
        chown -R "${saved_owners[$index]}" "$item"
      else
        chown "${saved_owners[$index]}" "$item"
      fi
      index=$((index + 1))
    done
  fi
fi

for label in $loaded; do
  plist="${wk_plist_dir}/${label}.plist"
  if [[ "$dry_run" -eq 1 ]]; then
    echo "dry-run: launchctl bootstrap ${wk_domain} ${plist}"
  else
    launchctl bootstrap "$wk_domain" "$plist"
  fi
done
