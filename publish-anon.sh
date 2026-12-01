#!/usr/bin/env bash
set -euo pipefail

# Usage:
#   ./publish-anon.sh <github-remote-url> [branch]
#   ./publish-anon.sh --create <owner/repo-name> [--private]
#
# Examples:
#   ./publish-anon.sh https://github.com/your-org/anon-repo.git
#   ./publish-anon.sh --create your-org/anon-repo --private

ANON_NAME="${ANON_NAME:-Anonymous}"
ANON_EMAIL="${ANON_EMAIL:-anon@users.noreply.github.com}"
ANON_DATE="${ANON_DATE:-2020-01-01T00:00:00Z}"
COMMIT_MSG="${COMMIT_MSG:-Initial commit}"

MODE="url"
REMOTE_URL=""
REPO_SLUG=""
VISIBILITY="--public"
BRANCH="main"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --create)
      MODE="create"
      REPO_SLUG="${2:?Missing repo slug (owner/repo)}"
      shift 2
      ;;
    --private)
      VISIBILITY="--private"
      shift
      ;;
    --public)
      VISIBILITY="--public"
      shift
      ;;
    *)
      if [[ -z "$REMOTE_URL" ]]; then
        REMOTE_URL="$1"
      else
        BRANCH="$1"
      fi
      shift
      ;;
  esac
done

SRC_DIR="$(pwd)"
TMP_DIR="$(mktemp -d)"
trap 'rm -rf "$TMP_DIR"' EXIT

# Copy files while excluding .git (and common build/env artifacts if desired)
rsync -a \
  --exclude='.git/' \
  --exclude='node_modules/' \
  --exclude='.env' \
  --exclude='.env.*' \
  "$SRC_DIR/" "$TMP_DIR/"

cd "$TMP_DIR"

git init -b "$BRANCH"
git config user.name "$ANON_NAME"
git config user.email "$ANON_EMAIL"
git add -A

GIT_AUTHOR_NAME="$ANON_NAME" \
GIT_AUTHOR_EMAIL="$ANON_EMAIL" \
GIT_AUTHOR_DATE="$ANON_DATE" \
GIT_COMMITTER_NAME="$ANON_NAME" \
GIT_COMMITTER_EMAIL="$ANON_EMAIL" \
GIT_COMMITTER_DATE="$ANON_DATE" \
  git commit -m "$COMMIT_MSG"

if [[ "$MODE" == "create" ]]; then
  command -v gh >/dev/null 2>&1 || {
    echo "Error: GitHub CLI (gh) is required for --create." >&2
    exit 1
  }
  gh repo create "$REPO_SLUG" "$VISIBILITY" --source=. --remote=origin --push
else
  [[ -n "$REMOTE_URL" ]] || {
    echo "Error: Provide a GitHub remote URL or use --create <owner/repo>." >&2
    exit 1
  }
  git remote add origin "$REMOTE_URL"
  git push -u origin "$BRANCH" --force
fi

echo "Pushed anonymized snapshot to GitHub."