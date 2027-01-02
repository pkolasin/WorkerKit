# shellcheck shell=bash
# Shared helpers for the macOS launchd scripts. Written for the Bash 3.2 that ships with macOS.
# Names and default paths come from workerkit.app.json next to the published app.
# macOS has no separate install path in the manifest, so the Linux paths are reused:
# install directory /opt/<kebab>, named instances under /var/lib/<kebab>.

workerkit_manifest_path() {
  local script_dir publish_dir
  script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
  publish_dir="$(cd "${script_dir}/../.." && pwd)"
  printf '%s\n' "${publish_dir}/workerkit.app.json"
}

workerkit_manifest_get() {
  local manifest="$1"
  local key="$2"
  local line value
  if [[ ! -f "$manifest" ]]; then
    echo "Missing ${manifest}. Publish the connector so WorkerKit writes workerkit.app.json next to the app." >&2
    exit 1
  fi

  line="$(grep -E "^  \"${key}\": \"" "$manifest" | head -n 1 || true)"
  if [[ -z "$line" ]]; then
    echo "workerkit.app.json is missing \"${key}\"." >&2
    exit 1
  fi

  value="${line#*: \"}"
  value="${value%\",}"
  value="${value%\"}"
  printf '%s\n' "$value"
}

# Instance names follow InstanceLocator.Validate: 1-40 characters, a lowercase letter or digit,
# then lowercase letters, digits, or hyphens.
workerkit_validate_instance() {
  if [[ ! "$1" =~ ^[a-z0-9][a-z0-9-]{0,39}$ ]]; then
    echo "Invalid instance name '$1'. Use 1-40 characters: a lowercase letter or digit, then lowercase letters, digits, or hyphens." >&2
    exit 1
  fi
}

# Replaces every occurrence of a literal placeholder. Unlike ${var//pat/rep}, the
# replacement is not interpreted, so an escaped ampersand stays literal on Bash 5.2+.
workerkit_replace() {
  local text="$1"
  local pat="$2"
  local rep="$3"
  local out=""
  while [[ "$text" == *"$pat"* ]]; do
    out="${out}${text%%"$pat"*}${rep}"
    text="${text#*"$pat"}"
  done
  printf '%s' "${out}${text}"
}

workerkit_xml_escape() {
  local value="$1"
  value="$(workerkit_replace "$value" '&' '&amp;')"
  value="$(workerkit_replace "$value" '<' '&lt;')"
  value="$(workerkit_replace "$value" '>' '&gt;')"
  printf '%s' "$value"
}

# Prints the launchd label for an instance. The default instance uses the kebab name.
workerkit_label() {
  local kebab="$1"
  local instance="$2"
  if [[ "$instance" == "default" ]]; then
    printf '%s\n' "$kebab"
  else
    printf '%s.%s\n' "$kebab" "$instance"
  fi
}

# Resolves the launchd domain, plist directory, and owner for daemon or agent mode.
# Sets: wk_domain, wk_plist_dir, wk_plist_owner
# shellcheck disable=SC2034
workerkit_resolve_mode() {
  local agent="$1"
  if [[ "$agent" -eq 1 ]]; then
    wk_domain="gui/$(id -u)"
    wk_plist_dir="${HOME}/Library/LaunchAgents"
    wk_plist_owner="$(id -un)"
  else
    wk_domain="system"
    wk_plist_dir="/Library/LaunchDaemons"
    wk_plist_owner="root"
  fi
}

workerkit_require_privilege() {
  local agent="$1"
  local dry_run="$2"
  if [[ "$dry_run" -eq 1 || "$agent" -eq 1 ]]; then
    return 0
  fi
  if [[ "$(id -u)" -ne 0 ]]; then
    echo "Run this script with sudo, or pass --agent to install a LaunchAgent for the current user." >&2
    exit 1
  fi
}

workerkit_job_loaded() {
  local domain="$1"
  local label="$2"
  command -v launchctl >/dev/null 2>&1 || return 1
  launchctl print "${domain}/${label}" >/dev/null 2>&1
}

workerkit_bootout() {
  local domain="$1"
  local label="$2"
  local dry_run="$3"
  if [[ "$dry_run" -eq 1 ]]; then
    echo "dry-run: launchctl bootout ${domain}/${label}"
    return 0
  fi
  if workerkit_job_loaded "$domain" "$label"; then
    launchctl bootout "${domain}/${label}"
    workerkit_wait_unloaded "$domain" "$label"
  fi
}

# Waits until launchd has removed the job, so a following bootstrap does not race the shutdown.
workerkit_wait_unloaded() {
  local domain="$1"
  local label="$2"
  local i=0
  while workerkit_job_loaded "$domain" "$label"; do
    i=$((i + 1))
    if [[ "$i" -ge 60 ]]; then
      echo "Timed out waiting for ${domain}/${label} to stop." >&2
      return 1
    fi
    sleep 1
  done
}

# Verifies a code signature when codesign is available. Never signs or changes the binary.
workerkit_verify_signature() {
  local target="$1"
  if [[ ! -e "$target" ]]; then
    return 0
  fi
  if ! command -v codesign >/dev/null 2>&1; then
    echo "codesign is not available; skipping signature verification of ${target}."
    return 0
  fi
  if codesign --verify --strict "$target" >/dev/null 2>&1; then
    echo "Signature verified: ${target}"
  else
    echo "Warning: ${target} has no valid code signature. macOS on Apple silicon requires at least an ad-hoc signature, which the .NET SDK adds when it builds on a Mac. Sign and notarize distributed builds before copying them; this script does not sign or remove quarantine." >&2
  fi
}

# Renders a generated plist template.
# Arguments: template output label install_dir exe instance instance_dir user group agent
workerkit_render_plist() {
  local template="$1"
  local output="$2"
  local label="$3"
  local install_dir="$4"
  local exe="$5"
  local instance="$6"
  local instance_dir="$7"
  local user="$8"
  local group="$9"
  local agent="${10}"
  local line user_block=""
  local esc_install esc_exe esc_instance esc_instance_dir esc_user esc_group dotnet_root

  if [[ ! -f "$template" ]]; then
    echo "Missing plist template ${template}." >&2
    exit 1
  fi

  esc_install="$(workerkit_xml_escape "$install_dir")"
  esc_exe="$(workerkit_xml_escape "$exe")"
  esc_instance="$(workerkit_xml_escape "$instance")"
  esc_instance_dir="$(workerkit_xml_escape "$instance_dir")"
  esc_user="$(workerkit_xml_escape "$user")"
  esc_group="$(workerkit_xml_escape "$group")"

  if [[ "$agent" -eq 0 ]]; then
    user_block="    <key>UserName</key>
    <string>${esc_user}</string>
    <key>GroupName</key>
    <string>${esc_group}</string>
"
  fi

  : > "$output"
  while IFS= read -r line || [[ -n "$line" ]]; do
    if [[ "$line" == "{{UserBlock}}" ]]; then
      printf '%s' "$user_block" >> "$output"
      continue
    fi
    line="$(workerkit_replace "$line" "{{InstallDir}}" "$esc_install")"
    line="$(workerkit_replace "$line" "{{Executable}}" "$esc_exe")"
    line="$(workerkit_replace "$line" "{{InstanceDir}}" "$esc_instance_dir")"
    line="$(workerkit_replace "$line" "{{Instance}}" "$esc_instance")"
    if [[ "$line" == "        <key>DOTNET_NOLOGO</key>" && -n "${DOTNET_ROOT:-}" ]]; then
      # launchd does not inherit the shell environment. Keep a custom .NET installation discoverable.
      printf '%s\n' '        <key>DOTNET_ROOT</key>' >> "$output"
      dotnet_root="$(workerkit_xml_escape "$DOTNET_ROOT")"
      printf '        <string>%s</string>\n' "$dotnet_root" >> "$output"
    fi
    printf '%s\n' "$line" >> "$output"
  done < "$template"
}

# Prints the users that received access to the install directory for the default instance.
workerkit_default_access_users() {
  local dir="$1"
  [[ "$(uname -s)" == "Darwin" && -d "$dir" ]] || return 0
  # shellcheck disable=SC2012
  ls -lde "$dir" | awk '/^ *[0-9]+: user:[^ ]+ allow / && /add_file/ {sub(/^ *[0-9]+: user:/,""); sub(/ allow .*/,""); print}'
}

# The default instance creates .lock, instance.pid, control.sock, and status files
# directly in the install directory. macOS ACLs give the service account only the
# access needed for those files. The directory and the binaries remain owned by root.
workerkit_grant_default_access() {
  local dir="$1"
  local service_user="$2"
  local previous name file owner uid
  [[ "$(uname -s)" == "Darwin" ]] || return 0

  while IFS= read -r previous; do
    [[ -n "$previous" ]] || continue
    if [[ "$previous" != "$service_user" ]]; then
      chmod -a "user:${previous} allow list,search,add_file" "$dir"
      chmod -a "user:${previous} allow delete,file_inherit,only_inherit" "$dir"
    fi
  done < <(workerkit_default_access_users "$dir")

  chmod +t "$dir"
  chmod +a "user:${service_user} allow list,search,add_file" "$dir"
  chmod +a "user:${service_user} allow delete,file_inherit,only_inherit" "$dir"

  # Files left by an earlier run do not inherit a newly added ACL.
  uid="$(id -u "$service_user")"
  for name in instance.pid control.sock workers.json health.json; do
    file="$dir/$name"
    if [[ ( -e "$file" || -S "$file" ) && ! -L "$file" ]]; then
      owner="$(stat -f '%u' "$file")"
      if [[ "$owner" == "$uid" ]]; then
        chmod +a "user:${service_user} allow delete" "$file"
      fi
    fi
  done
}

# A newly copied application file must not inherit permission for the service account to delete it.
workerkit_clear_copied_access() {
  local dir="$1"
  local target="$2"
  local service_user entry
  [[ "$(uname -s)" == "Darwin" && -d "$dir" ]] || return 0
  [[ ! -L "$target" ]] || return 0
  while IFS= read -r service_user; do
    [[ -n "$service_user" ]] || continue
    # shellcheck disable=SC2012
    entry="$(ls -lde "$target" | awk -v who="user:${service_user}" '{sub(/^ *[0-9]+: /,""); if ($1 == who && $2 == "inherited" && $3 == "allow") print}')"
    if [[ -n "$entry" ]]; then
      chmod -a "user:${service_user} allow delete" "$target"
    fi
  done < <(workerkit_default_access_users "$dir")
}

# Copies a publish directory into the install directory without replacing existing appsettings files.
workerkit_copy_publish() {
  local source="$1"
  local dest="$2"
  local dry_run="$3"
  local file base
  if [[ "$dry_run" -eq 1 ]]; then
    echo "dry-run: copy ${source}/ to ${dest}/ (existing appsettings*.json are kept)"
    return 0
  fi
  mkdir -p "$dest"
  for file in "$source"/* "$source"/.[!.]* "$source"/..?*; do
    [[ -e "$file" || -L "$file" ]] || continue
    base="$(basename "$file")"
    case "$base" in
      appsettings*.json)
        if [[ -e "${dest}/${base}" ]]; then
          continue
        fi
        ;;
      .lock|instance.pid)
        continue
        ;;
    esac
    rm -rf "${dest:?}/${base}"
    cp -Rp "$file" "${dest}/${base}"
    workerkit_clear_copied_access "$dest" "${dest}/${base}"
  done
}

# Resolves the service account for a daemon. Refuses root.
# Sets wk_user and wk_group.
# shellcheck disable=SC2034
workerkit_resolve_user() {
  local requested="$1"
  local fallback="$2"
  local agent="$3"
  local dry_run="$4"
  if [[ "$agent" -eq 1 ]]; then
    wk_user="$(id -un)"
    wk_group="$(id -gn)"
    return 0
  fi
  if [[ -z "$requested" ]]; then
    requested="$fallback"
  fi
  if [[ "$requested" == "root" ]]; then
    echo "Refusing to run the daemon as root. Pass --user with a non-privileged account." >&2
    exit 1
  fi
  if [[ ! "$requested" =~ ^[A-Za-z_][A-Za-z0-9._-]*$ ]]; then
    echo "Invalid user name '${requested}'." >&2
    exit 1
  fi
  if ! id "$requested" >/dev/null 2>&1; then
    if [[ "$dry_run" -eq 1 ]]; then
      echo "dry-run: user ${requested} does not exist on this machine"
    else
      echo "User '${requested}' does not exist. Create a non-privileged account first, or pass --user." >&2
      exit 1
    fi
  fi
  wk_user="$requested"
  if id "$requested" >/dev/null 2>&1; then
    wk_group="$(id -gn "$requested")"
  else
    wk_group="$requested"
  fi
}
