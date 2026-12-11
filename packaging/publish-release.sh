# Shared by packaging/macos/package.sh and packaging/linux/package-appimage.sh (sourced, not run).
# --publish adds the built .dmg / AppImage files to the existing GitHub release v<Version>.
# The release itself, with the Windows packages, is created by build.ps1 first; the applications offer an update
# on a platform only after its package is in the release (order: Windows, macOS, Linux).

PUBLISH=0
PUBLISH_FILES=()
GH_REPO="${GH_REPO:-andysu/gv-rv}"

# Splits the script arguments into --publish and the target names (gv-rv, gv-live).
parse_publish_args() {
  local -a targets=()
  local arg
  for arg in "$@"; do
    case "$arg" in
      --publish) PUBLISH=1 ;;
      -*)
        echo "Unknown option '$arg' (expected --publish)" >&2
        exit 1
        ;;
      *) targets+=("$arg") ;;
    esac
  done

  if [[ ${#targets[@]} -gt 0 ]]; then
    TARGETS="${targets[*]}"
  fi
}

# Checks before anything is built: gh is installed and signed in, the packages are built in Release (not reused),
# the working tree is clean, HEAD is the commit of the tag v<Version> on GitHub and the release exists,
# so the packages match the release.
publish_preflight() {
  local root_dir="$1" version="$2"
  local tag="v$version"

  [[ "$PUBLISH" == "1" ]] || return 0

  if ! command -v gh >/dev/null 2>&1; then
    echo "--publish needs the GitHub CLI 'gh' (https://cli.github.com), signed in with 'gh auth login'." >&2
    exit 1
  fi

  # Packages for a release are always built now, in Release, from the release commit.
  if [[ "${SKIP_PUBLISH:-0}" == "1" || "${CONFIGURATION:-Release}" != "Release" ]]; then
    echo "--publish: build the packages again in Release (do not set SKIP_PUBLISH=1 or another CONFIGURATION)." >&2
    exit 1
  fi

  if [[ -n "$(git -C "$root_dir" status --porcelain)" ]]; then
    echo "--publish: the working tree has uncommitted changes; packages must be built from the release commit." >&2
    exit 1
  fi

  # The tag as it is on GitHub: a local tag may be stale if the release was recreated.
  local tag_commit head_commit
  if ! tag_commit="$(gh api "repos/$GH_REPO/commits/$tag" --jq .sha)"; then
    echo "--publish: tag $tag was not found in $GH_REPO; build.ps1 creates the release and the tag first." >&2
    exit 1
  fi

  head_commit="$(git -C "$root_dir" rev-parse HEAD)"
  if [[ "$tag_commit" != "$head_commit" ]]; then
    echo "--publish: HEAD is not the commit of $tag on GitHub ($tag_commit); check out that commit to build its packages." >&2
    exit 1
  fi

  if ! gh release view "$tag" --repo "$GH_REPO" >/dev/null; then
    echo "--publish: release $tag was not found in $GH_REPO; build.ps1 creates it with the Windows packages first." >&2
    exit 1
  fi
}

# Remembers a built package for upload.
publish_add() {
  PUBLISH_FILES+=("$1")
}

# Uploads the remembered packages to the release v<Version>; an asset with the same name is replaced.
publish_upload() {
  local version="$1"
  [[ "$PUBLISH" == "1" ]] || return 0

  if [[ ${#PUBLISH_FILES[@]} -eq 0 ]]; then
    echo "--publish: no packages were built, nothing to upload." >&2
    exit 1
  fi

  gh release upload "v$version" "${PUBLISH_FILES[@]}" --repo "$GH_REPO" --clobber
  echo "Uploaded to release v$version: ${PUBLISH_FILES[*]##*/}"
}
