#!/usr/bin/env bash
# Copies the Unity host project (Tests~/UnityProject) to a directory OUTSIDE the package
# folder and points its com.cuvara.hosting reference at the package.
#
# Why: inside the package folder, Library/PackageCache/com.cuvara.netcode@... sits below the
# package root and below a `~` folder, and Unity then does not bind the MonoScripts of the
# Netcode package (MonoScript.GetClass() is null, ConnectionProfile assets are written with
# `m_Script: {fileID: 0}`). Outside the package the scripts bind. See Documentation~/EDITOR-TESTS.md.
#
# Usage: Tests~/prepare-unity-host.sh <destination directory>
#   The destination is created if needed and its Packages/, ProjectSettings/ and Assets/ are
#   replaced. Library/ is never copied and a Library/ already in the destination is kept.
#   Destination inside the repository (CI uses ./.unity-host): file:../../sdk/com.cuvara.hosting
#   (relative, so a docker mount of the workspace resolves it).
#   Destination outside the repository: an absolute file: path.
set -euo pipefail

if [ "$#" -ne 1 ] || [ -z "$1" ]; then
  echo "usage: $0 <destination directory>" >&2
  exit 2
fi

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
source_project="$here/UnityProject"
package_root="$(cd "$here/.." && pwd)"
repo_root="$(cd "$package_root/../.." && pwd)"

mkdir -p "$1"
dest="$(cd "$1" && pwd)"

case "$dest/" in
  "$package_root"/*)
    echo "error: the destination must be outside the package folder ($package_root)." >&2
    exit 2
    ;;
esac

# Package reference as seen from <dest>/Packages (a file: path is relative to Packages/).
case "$dest/" in
  "$repo_root"/*)
    sub="${dest#"$repo_root"/}"
    up="../../"
    rest="$sub"
    while [ "$rest" != "${rest#*/}" ]; do
      up="$up../"
      rest="${rest#*/}"
    done
    package_ref="file:${up}${package_root#"$repo_root"/}"
    ;;
  *)
    # pwd -W gives the Windows form (C:/...) under Git Bash; plain pwd elsewhere.
    package_ref="file:$(cd "$package_root" && { pwd -W 2>/dev/null || pwd; })"
    ;;
esac

for item in Assets Packages ProjectSettings; do
  rm -rf "${dest:?}/$item"
  cp -R "$source_project/$item" "$dest/$item"
done

for file in "$dest/Packages/manifest.json" "$dest/Packages/packages-lock.json"; do
  # Both files carry the same reference: "file:../../.." (the package root, seen from the
  # in-package project). Fail loudly if it is not there, so a changed manifest cannot go unnoticed.
  grep -q '"file:\.\./\.\./\.\."' "$file" || { echo "error: no file:../../.. reference in $file" >&2; exit 1; }
  sed -i "s#\"file:\.\./\.\./\.\.\"#\"$package_ref\"#" "$file"
done

echo "host project: $dest"
echo "package ref:  $package_ref"
