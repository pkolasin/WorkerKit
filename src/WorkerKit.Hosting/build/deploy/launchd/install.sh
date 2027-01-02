#!/usr/bin/env bash
# Installs the published host as a macOS launchd job. Experimental: verified on a macOS CI runner, not yet on a real Mac.
# A LaunchDaemon runs as a non-privileged user (UserName). --agent installs a LaunchAgent
# for the current user, which starts only after that user logs in.
# Names and the default paths come from workerkit.app.json. The plist always passes --instance-dir.
#
#   sudo ./deploy/launchd/install.sh --user worker-kit-example
#   sudo ./deploy/launchd/install.sh --publish-dir /tmp/publish --user worker-kit-example
#   sudo ./deploy/launchd/install.sh --instance ares --user worker-kit-example
#   ./deploy/launchd/install.sh --agent --install-dir "$HOME/worker-kit-example"
#   ./deploy/launchd/install.sh --user worker-kit-example --dry-run
set -euo pipefail

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=workerkit-app.sh
source "${script_dir}/workerkit-app.sh"

manifest="$(workerkit_manifest_path)"
kebab="$(workerkit_manifest_get "$manifest" kebabName)"
service_name="$(workerkit_manifest_get "$manifest" serviceName)"
exe="$(workerkit_manifest_get "$manifest" linuxExecutable)"
assembly_file="$(workerkit_manifest_get "$manifest" assemblyFile)"

dry_run=0
agent=0
install_dir="$(workerkit_manifest_get "$manifest" linuxInstallPath)"
instances_root="$(workerkit_manifest_get "$manifest" linuxInstancesRoot)"
publish_dir=""
instance="default"
user=""

usage() {
  echo "Usage: install.sh [--publish-dir DIR] [--install-dir DIR] [--instances-root DIR] [--instance NAME] [--user NAME] [--agent] [--dry-run]" >&2
  exit 1
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --dry-run) dry_run=1; shift ;;
    --agent) agent=1; shift ;;
    --publish-dir)
      [[ $# -ge 2 ]] || usage
      publish_dir="$2"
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
    --instance)
      [[ $# -ge 2 ]] || usage
      instance="$2"
      shift 2
      ;;
    --user)
      [[ $# -ge 2 ]] || usage
      user="$2"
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
workerkit_resolve_user "$user" "$kebab" "$agent" "$dry_run"

if [[ "$agent" -eq 1 && -n "$user" && "$user" != "$(id -un)" ]]; then
  echo "--agent runs as the current user. Do not pass a different --user." >&2
  exit 1
fi

if [[ -n "$publish_dir" && ! -d "$publish_dir" ]]; then
  echo "Publish directory not found: $publish_dir" >&2
  exit 1
fi

label="$(workerkit_label "$kebab" "$instance")"
if [[ "$instance" == "default" ]]; then
  instance_dir="$install_dir"
  template="${script_dir}/${kebab}.plist.template"
else
  instance_dir="${instances_root}/${instance}"
  template="${script_dir}/${kebab}.instance.plist.template"
fi
plist_dest="${wk_plist_dir}/${label}.plist"

source_dir="$install_dir"
if [[ -n "$publish_dir" ]]; then
  source_dir="$publish_dir"
fi

if [[ ! -x "${source_dir}/${exe}" && ! -f "${source_dir}/${assembly_file}" && ! -x "${install_dir}/${exe}" && ! -f "${install_dir}/${assembly_file}" ]]; then
  if [[ "$dry_run" -eq 0 ]]; then
    echo "Missing ${source_dir}/${exe} (or ${assembly_file}). Publish the host first, or pass --publish-dir." >&2
    exit 1
  fi
  echo "dry-run: host binary not found yet in ${source_dir}"
fi

echo "Installing ${service_name} (instance: ${instance}, label: ${label}) as ${wk_domain} job running as ${wk_user}."

if [[ -n "$publish_dir" ]]; then
  publish_abs="$(cd "$publish_dir" && pwd)"
  install_abs="$install_dir"
  if [[ -d "$install_dir" ]]; then
    install_abs="$(cd "$install_dir" && pwd)"
  fi
  if [[ "$publish_abs" != "$install_abs" ]]; then
    workerkit_copy_publish "$publish_dir" "$install_dir" "$dry_run"
  fi
fi

if [[ "$dry_run" -eq 1 ]]; then
  echo "dry-run: mkdir -p ${instance_dir}/logs ${instance_dir}/data ${instance_dir}/temp"
  if [[ "$instance" != "default" && -f "${install_dir}/appsettings.instance.template.json" ]]; then
    echo "dry-run: copy appsettings.instance.template.json to ${instance_dir}/appsettings.json when missing"
  fi
  rendered="$(mktemp "${TMPDIR:-/tmp}/workerkit-plist.XXXXXX")"
  workerkit_render_plist "$template" "$rendered" "$label" "$install_dir" "$exe" "$instance" "$instance_dir" "$wk_user" "$wk_group" "$agent"
  echo "dry-run: render ${template} -> ${plist_dest}"
  echo "dry-run: rendered plist follows"
  cat "$rendered"
  rm -f "$rendered"
  echo "dry-run: ProgramArguments ${install_dir}/${exe} run --instance-dir ${instance_dir} --instance ${instance}"
  if [[ "$agent" -eq 0 ]]; then
    echo "dry-run: UserName ${wk_user}"
    echo "dry-run: chown root:wheel ${plist_dest} && chmod 644 ${plist_dest}"
    echo "dry-run: chown -R ${wk_user}:${wk_group} ${instance_dir}"
  else
    echo "dry-run: LaunchAgent runs as ${wk_user}; no UserName key"
  fi
  echo "dry-run: verify code signature of ${install_dir}/${exe} (no signing, no quarantine removal)"
  workerkit_bootout "$wk_domain" "$label" 1
  echo "dry-run: launchctl bootstrap ${wk_domain} ${plist_dest}"
  exit 0
fi

mkdir -p "${instance_dir}/logs" "${instance_dir}/data" "${instance_dir}/temp"
if [[ "$instance" != "default" && ! -f "${instance_dir}/appsettings.json" && -f "${install_dir}/appsettings.instance.template.json" ]]; then
  cp "${install_dir}/appsettings.instance.template.json" "${instance_dir}/appsettings.json"
  chmod 600 "${instance_dir}/appsettings.json"
fi

if [[ "$agent" -eq 0 ]]; then
  # Binaries stay owned by root. The service account writes only its instance data.
  chown -R root:wheel "$install_dir"
  chmod -R go-w "$install_dir"
  if [[ "$instance" != "default" ]]; then
    chown -R "${wk_user}:${wk_group}" "$instance_dir"
  fi
  if [[ "$instance" == "default" ]]; then
    for sub in logs data temp; do
      chown -R "${wk_user}:${wk_group}" "${install_dir}/${sub}"
    done
    for settings in "$install_dir"/appsettings*.json; do
      [[ -e "$settings" ]] || continue
      chown "${wk_user}:${wk_group}" "$settings"
    done
    workerkit_grant_default_access "$install_dir" "$wk_user"
  fi
fi

mkdir -p "$wk_plist_dir"
tmp_plist="$(mktemp "${TMPDIR:-/tmp}/workerkit-plist.XXXXXX")"
workerkit_render_plist "$template" "$tmp_plist" "$label" "$install_dir" "$exe" "$instance" "$instance_dir" "$wk_user" "$wk_group" "$agent"
if command -v plutil >/dev/null 2>&1; then
  plutil -lint "$tmp_plist"
fi

workerkit_bootout "$wk_domain" "$label" 0
install -m 0644 "$tmp_plist" "$plist_dest"
rm -f "$tmp_plist"
if [[ "$agent" -eq 0 ]]; then
  chown root:wheel "$plist_dest"
fi
chmod 644 "$plist_dest"

workerkit_verify_signature "${install_dir}/${exe}"
launchctl bootstrap "$wk_domain" "$plist_dest"
echo "Loaded ${wk_domain}/${label}."
