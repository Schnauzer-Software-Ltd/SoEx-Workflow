#!/usr/bin/env bash
# Builds JsonSchema.Net, JsonPointer.Net and Json.More.Net from their MIT source and packs them into
# eng/local-feed. The nuget.config of this repository takes these three packages from that folder
# only. Run this script one time in each clone, before the first restore.
#
# The source commit is the one that the nuget.org packages JsonSchema.Net 9.4.0 and JsonPointer.Net
# 7.0.2 name in their nuspec. Elsa needs JsonSchema.Net 9.4.0 or later.
#
# Needs: bash, git, the .NET 10 SDK, and unzip.
set -euo pipefail

COMMIT=399f198431f65cf6896fe6038f833ef6d0b27a39
REPO=https://github.com/json-everything/json-everything.git
LOCAL_REVISION=1001

here=$(cd "$(dirname "$0")" && pwd)
feed=$(cd "$here/../local-feed" && pwd)
work=$(mktemp -d -t json-everything.XXXXXX)
trap 'rm -rf "$work"' EXIT

echo "Fetching json-everything at $COMMIT"
git -C "$work" init -q src
git -C "$work/src" remote add origin "$REPO"
git -C "$work/src" fetch -q --depth 1 origin "$COMMIT"
git -C "$work/src" checkout -q FETCH_HEAD
test "$(git -C "$work/src" rev-parse HEAD)" = "$COMMIT"

cp "$here/Directory.Build.targets" "$work/src/Directory.Build.targets"

props=(-c Release -p:LocalRevision=$LOCAL_REVISION -p:ContinuousIntegrationBuild=true)
src="$work/src/src"
out="$work/out"

# JsonSchema.csproj adds its own build output to the package by hand, so it is built first and then
# packed with --no-build, as the upstream publish workflow does.
dotnet build "$src/JsonSchema/JsonSchema.csproj" "${props[@]}" -nologo -v:q
dotnet pack "$src/Json.More/Json.More.csproj" "${props[@]}" --no-build -o "$out" -nologo -v:q
dotnet pack "$src/JsonPointer/JsonPointer.csproj" "${props[@]}" --no-build -o "$out" -nologo -v:q
dotnet pack "$src/JsonSchema/JsonSchema.csproj" "${props[@]}" -p:ResourceLanguage=base --no-build -o "$out" -nologo -v:q

for id in Json.More.Net JsonPointer.Net JsonSchema.Net; do
  pkg=$(ls "$out/$id".*.$LOCAL_REVISION.nupkg)
  if unzip -Z1 "$pkg" | grep -qi 'osmfeula'; then
    echo "error: $pkg contains OSMFEULA.txt" >&2
    exit 1
  fi
  unzip -p "$pkg" "$id.nuspec" | grep -q '<license type="expression">MIT</license>' \
    || { echo "error: $pkg does not declare the MIT licence" >&2; exit 1; }
  cp "$pkg" "$feed/"
  echo "Packed $(basename "$pkg")"
done
