#!/usr/bin/env bash
# Packs every package in .github/packages.txt into an empty directory and writes SHA256SUMS there.
# Usage: pack.sh <output directory> [dotnet pack arguments]
#
# packages.txt is in dependency order, and SHA256SUMS keeps that order. A release pushes packages in
# the order SHA256SUMS lists them, so one that stops part way never leaves a package on nuget.org
# whose dependencies are not there.
set -euo pipefail

root="$(cd "$(dirname "$0")/../.." && pwd)"
mkdir -p "$1"
out="$(cd "$1" && pwd)"
shift

if compgen -G "$out/*.nupkg" > /dev/null; then
  echo "$out already holds packages. Empty it first, so that it ends up with one version." >&2
  exit 1
fi

files=()
while IFS= read -r package || [ -n "$package" ]; do
  package="${package%$'\r'}"
  dotnet pack "$root/src/$package/$package.csproj" -c Release -o "$out" "$@" < /dev/null
  # A non-packable project exits successfully without writing a package.
  packed=("$out/$package".[0-9]*.nupkg)
  if [ "${#packed[@]}" -ne 1 ] || [ ! -f "${packed[0]}" ]; then
    echo "Expected one package for $package, found: ${packed[*]}" >&2
    exit 1
  fi
  files+=("$(basename "${packed[0]}")")
done < "$root/.github/packages.txt"

cd "$out"
sha256sum --text "${files[@]}" > SHA256SUMS
cat SHA256SUMS
