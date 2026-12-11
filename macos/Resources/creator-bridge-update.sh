#!/bin/zsh
# Both desktop companions ship this updater for the same Premiere plugin.
set -euo pipefail
umask 077
autoload -Uz is-at-least

mode=${1:-}
expected=${2:-}
preference=${4:-}
uxp_root="${3:-${HOME}}/Library/Application Support/Adobe/UXP"
install_root="$uxp_root/Plugins/External"
registry="$uxp_root/PluginsInfo/v1/premierepro.json"
plugin_id=fr.clipflow.premiere.bridge
repository=Coraubanne/CreatorBridge
adobe_installer="/Library/Application Support/Adobe/Adobe Desktop Common/RemoteComponents/UPI/UnifiedPluginInstallerAgent/UnifiedPluginInstallerAgent.app/Contents/MacOS/UnifiedPluginInstallerAgent"
files=(manifest.json index.html index.js styles.css LICENSE)
workspace="$(/usr/bin/mktemp -d "${TMPDIR:-/tmp}/creator-bridge-update.XXXXXX")"
stage=""
registration_stage=""
trap '[[ -z "$registration_stage" ]] || /bin/rm -f -- "$registration_stage"; [[ -z "$stage" ]] || /bin/rm -rf -- "$stage"; /bin/rm -rf -- "$workspace"' EXIT

valid_version() {
  [[ "$1" =~ '^(0|[1-9][0-9]{0,7})\.(0|[1-9][0-9]{0,7})\.(0|[1-9][0-9]{0,7})$' ]]
}

manifest_value() {
  /usr/bin/plutil -extract "$2" raw -o - "$1/manifest.json" 2>/dev/null
}

valid_plugin() {
  local folder=$1 file
  [[ -d "$folder" && ! -L "$folder" ]] || return 1
  for file in manifest.json index.html index.js styles.css; do
    [[ -s "$folder/$file" && ! -L "$folder/$file" ]] || return 1
  done
  [[ "$(manifest_value "$folder" id)" == "$plugin_id" &&
     "$(manifest_value "$folder" host.app)" == premierepro &&
     "$(manifest_value "$folder" main)" == index.html ]]
}

installed_version() {
  local folder version newest=0.0.0
  for folder in "$install_root"/${plugin_id}_*(N/); do
    valid_plugin "$folder" || continue
    version="$(manifest_value "$folder" version)"
    valid_version "$version" || continue
    [[ "${folder:t}" == "${plugin_id}_${version}" ]] || continue
    if is-at-least "$newest" "$version"; then newest=$version; fi
  done
  print -r -- "$newest"
}

result() {
  printf '{"ok":true,"currentVersion":"%s","latestVersion":"%s","available":%s,"installed":%s}\n' "$1" "$2" "$3" "$4"
}

premiere_selected() {
  [[ -z "$preference" || "$(/usr/bin/plutil -extract outputMode raw -o - "$preference" 2>/dev/null)" == premiere ]]
}

lock_installation() {
  local lock
  [[ -d "$install_root" && ! -L "$install_root" ]]
  zmodload zsh/system
  lock="$install_root/.creator-bridge.lock"
  [[ ! -L "$lock" ]]
  : >> "$lock"
  zsystem flock -t 10 -f bridge_lock "$lock"
  premiere_selected
}

register_version() {
  local version=$1 folder="$install_root/${plugin_id}_${1}"
  local entry_path="\$localPlugins/External/${plugin_id}_${version}"
  local prefix="\$localPlugins/External/${plugin_id}_"
  local minimum snapshot="$workspace/premiere-registration.json"
  local count index key old_path old_version record
  local found=false existing=false first_record=""

  valid_plugin "$folder"
  minimum="$(manifest_value "$folder" host.minVersion)"
  valid_version "$minimum"
  /bin/mkdir -p "${registry:h}"
  [[ ! -L "${registry:h}" && ! -L "$registry" ]]
  registration_stage="$(/usr/bin/mktemp "${registry:h}/.creator-bridge.XXXXXX")"
  if [[ -e "$registry" ]]; then
    [[ -f "$registry" ]]
    /bin/cp -p -- "$registry" "$snapshot"
    /bin/cp -p -- "$snapshot" "$registration_stage"
    existing=true
  else
    print -r -- '{"plugins":[]}' > "$registration_stage"
  fi

  count="$(/usr/bin/plutil -extract plugins raw -expect array -o - "$registration_stage")"
  for (( index = 0; index < count; index++ )); do
    key="plugins.$index"
    [[ "$(/usr/bin/plutil -extract "$key.pluginId" raw -expect string -o - "$registration_stage" 2>/dev/null)" == "$plugin_id" ]] || continue
    old_path="$(/usr/bin/plutil -extract "$key.path" raw -expect string -o - "$registration_stage")"
    old_version="${old_path#"$prefix"}"
    # Leave installations managed from another location to their own installer.
    valid_version "$old_version"
    [[ "$old_path" == "$prefix$old_version" ]]
    # Adobe may leave its previous version marked for uninstall until Premiere exits.
    [[ "$(/usr/bin/plutil -extract "$key.status" raw -o - "$registration_stage" 2>/dev/null)" == uninstalling ]] && continue
    found=true
    if [[ "$old_path" != "$entry_path" ||
          "$(/usr/bin/plutil -extract "$key.versionString" raw -o - "$registration_stage" 2>/dev/null)" != "$version" ||
          "$(/usr/bin/plutil -extract "$key.hostMinVersion" raw -o - "$registration_stage" 2>/dev/null)" != "$minimum" ]]; then
      /usr/bin/plutil -replace "$key.path" -string "$entry_path" "$registration_stage"
      /usr/bin/plutil -replace "$key.versionString" -string "$version" "$registration_stage"
      /usr/bin/plutil -replace "$key.hostMinVersion" -string "$minimum" "$registration_stage"
    fi
    record="$(/usr/bin/plutil -extract "$key" xml1 -o - "$registration_stage")"
    if [[ -z "$first_record" ]]; then
      first_record=$record
    elif [[ "$record" == "$first_record" ]]; then
      /usr/bin/plutil -remove "$key" "$registration_stage"
      index=$((index - 1))
      count=$((count - 1))
    fi
  done
  if [[ "$found" == false ]]; then
    record="$(printf '{"pluginId":"%s","path":"%s","versionString":"%s","hostMinVersion":"%s","name":"Creator Bridge","status":"enabled","type":"uxp"}' "$plugin_id" "$entry_path" "$version" "$minimum")"
    /usr/bin/plutil -insert plugins -json "$record" -append "$registration_stage"
  fi

  if [[ "$existing" == true ]]; then
    [[ ! -L "$registry" ]]
    /usr/bin/cmp -s -- "$snapshot" "$registry"
    if /usr/bin/cmp -s -- "$snapshot" "$registration_stage"; then return 0; fi
  else
    [[ ! -e "$registry" && ! -L "$registry" ]]
  fi
  /bin/mv -f -- "$registration_stage" "$registry"
  registration_stage=""
}

install_with_adobe() {
  local payload=$1 version=$2 listing archive="$workspace/CreatorBridge-$2.ccx"
  # Adobe's installer acts on the current system account, regardless of uxp_root.
  [[ -x "$adobe_installer" && "$uxp_root" == "${HOME}/Library/Application Support/Adobe/UXP" ]] || return 1
  listing="$("$adobe_installer" --list all 2>/dev/null)" || return 1
  if [[ "${payload:h}" == "$install_root" ]] &&
     print -r -- "$listing" | /usr/bin/awk -v version="$version" '
       NF >= 3 && $(NF-2) == "Creator" && $(NF-1) == "Bridge" && $NF == version { found = 1 }
       END { exit !found }
     '; then
    return 0
  fi
  (cd "$payload" && /usr/bin/zip -X -q "$archive" "${files[@]}") || return 1
  "$adobe_installer" --install "$archive" >/dev/null 2>&1 || return 1
  valid_plugin "$install_root/${plugin_id}_$version" &&
    [[ "$(manifest_value "$install_root/${plugin_id}_$version" version)" == "$version" ]]
}

repair_current_version() {
  local current bridge_lock
  [[ -d "$install_root" ]] || return 0
  lock_installation
  current="$(installed_version)"
  if [[ "$current" != 0.0.0 ]]; then
    register_version "$current"
  fi
  zsystem flock -u "$bridge_lock"
}

install_payload() {
  local payload=$1 latest=$2 current target bridge_lock installed=false
  valid_plugin "$payload"
  [[ "$(manifest_value "$payload" version)" == "$latest" ]]
  /bin/mkdir -p "$install_root"
  lock_installation
  current="$(installed_version)"
  if ! is-at-least "$latest" "$current"; then
    target="$install_root/${plugin_id}_${latest}"
    if ! install_with_adobe "$payload" "$latest"; then
      [[ ! -e "$target" && ! -L "$target" ]]
      stage="$(/usr/bin/mktemp -d "$install_root/.creator-bridge-stage.XXXXXX")"
      /usr/bin/ditto "$payload" "$stage/plugin"
      /bin/mv -- "$stage/plugin" "$target"
    fi
    current=$latest
    installed=true
  else
    install_with_adobe "$install_root/${plugin_id}_$current" "$current" || true
  fi
  # Only Adobe knows which paths its catalog can restore. Keep old payloads on
  # disk when we register directly, so an Adobe refresh still has a working copy.
  register_version "$current"
  result "$current" "$latest" false "$installed"
}

if [[ "$mode" == install-local ]]; then
  bundled_version="$(manifest_value "$expected" version)"
  valid_version "$bundled_version"
  install_payload "$expected" "$bundled_version"
  exit 0
fi

# Use a stable release and its GitHub-provided digest. The browser never supplies URLs.
premiere_selected
if [[ "$mode" == check || "$mode" == repair ]]; then
  repair_current_version
fi
current="$(installed_version)"
if [[ "$mode" == repair ]]; then
  result "$current" "$current" false false
  exit 0
fi
release="$workspace/release.json"
http_status="$(/usr/bin/curl -q -sS --proto '=https' --connect-timeout 4 --max-time 10 \
  --max-filesize 1048576 -H 'Accept: application/vnd.github+json' \
  -o "$release" -w '%{http_code}' "https://api.github.com/repos/$repository/releases/latest")"
if [[ "$http_status" == 404 && "$mode" == check ]]; then
  result "$current" "" false false
  exit 0
fi
[[ "$http_status" == 200 ]]
[[ "$(/usr/bin/plutil -extract draft raw -o - "$release")" == false &&
   "$(/usr/bin/plutil -extract prerelease raw -o - "$release")" == false ]]
tag="$(/usr/bin/plutil -extract tag_name raw -o - "$release")"
latest=${tag#v}
[[ "$tag" == "v$latest" ]]
valid_version "$latest"
if is-at-least "$latest" "$current"; then
  if [[ "$mode" == install && "$expected" == "$latest" && "$current" == "$latest" ]]; then
    install_payload "$install_root/${plugin_id}_$current" "$current"
    exit 0
  fi
  result "$current" "$latest" false false
  exit 0
fi

asset="CreatorBridge-$tag.zip"
digest=""
for (( index = 0; index < 100; index++ )); do
  name="$(/usr/bin/plutil -extract "assets.$index.name" raw -o - "$release" 2>/dev/null)" || break
  [[ "$name" == "$asset" ]] || continue
  digest="$(/usr/bin/plutil -extract "assets.$index.digest" raw -o - "$release")"
  break
done
[[ "$digest" =~ '^sha256:[0-9a-f]{64}$' ]]
if [[ "$mode" == check ]]; then
  result "$current" "$latest" true false
  exit 0
fi
[[ "$mode" == install && "$expected" == "$latest" ]]

archive="$workspace/$asset"
/usr/bin/curl -q -fsSL --proto '=https' --proto-redir '=https' --connect-timeout 4 --max-time 25 \
  --max-filesize 2097152 -o "$archive" "https://github.com/$repository/releases/download/$tag/$asset"
actual="$(/usr/bin/shasum -a 256 "$archive")"
[[ "${actual%% *}" == "${digest#sha256:}" ]]

payload="$workspace/plugin"
/bin/mkdir "$payload"
# Read only the five expected files and cap expanded file size. Never extract archive paths.
for file in "${files[@]}"; do
  (ulimit -f 2048; /usr/bin/unzip -p "$archive" "$file" > "$payload/$file")
done
install_payload "$payload" "$latest"
